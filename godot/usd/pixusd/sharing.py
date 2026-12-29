"""What other parts of a file are made of a prim, so that a change of that one doesn't change them.

In USD a prim can refer to another one of the same file, and copies are made of prims that can also be seen by
themselves. What is written about those goes to all of them. So the others get what they had before written on them.
"""

from pxr import Sdf, Usd, UsdGeom, UsdShade

from .geometry import IN_COPIES, bound_material, is_solid

# Also classes, since what is in them can be made of what is seen, and copies of it.
INSIDE = Usd.TraverseInstanceProxies(IN_COPIES)
MOST = 5000


class Sharing:
    def __init__(self, writer):
        self.writer = writer
        self.stage = writer.stage
        self.before = writer.before
        # Which prims are made of one, by its path.
        self.made_of = {}
        # New prims, with the one of the file that they are copies of.
        self.origins = {}
        # What instancers make copies of now, by the instancer and what it was before.
        self.own = {}
        self.instancers = []
        self.users = []
        for prim in Usd.PrimRange(self.before.GetPseudoRoot(), INSIDE):
            self._look_at(prim)

    def _look_at(self, prim):
        path = prim.GetPath()
        if prim.HasAuthoredReferences() or prim.HasAuthoredInherits() or prim.HasAuthoredSpecializes() or prim.HasAuthoredPayloads():
            index = (prim.GetPrimInPrototype() if prim.IsInstanceProxy() else prim).ComputeExpandedPrimIndex()
            home, waiting = index.rootNode.layerStack, list(index.rootNode.children)
            while waiting:
                node = waiting.pop()
                waiting.extend(node.children)
                source = node.path.StripAllVariantSelections()
                if node.layerStack == home and source != path and source.IsPrimPath():
                    self.made_of.setdefault(source, {})[path] = None
        if prim.IsA(UsdGeom.PointInstancer):
            self.instancers.append((path, UsdGeom.PointInstancer(prim).GetPrototypesRel().GetTargets()))
        for relationship in prim.GetAuthoredRelationships():
            if relationship.GetName().startswith(("material:binding", "skel:")):
                self.users.extend((path, target.GetPrimPath()) for target in relationship.GetTargets())
        if prim.IsA(UsdShade.Shader) or prim.IsA(UsdShade.NodeGraph):
            for attribute in prim.GetAuthoredAttributes():
                if attribute.HasAuthoredConnections():
                    self.users.extend((path, target.GetPrimPath()) for target in attribute.GetConnections())

    def needed(self, path, gone):
        """What is in a prim and used by something outside that stays."""
        path = Sdf.Path(path)
        return {str(target) for user, target in self.users
                if target.HasPrefix(path) and not user.HasPrefix(path) and not any(user.HasPrefix(other) for other in gone)}

    def part(self, entries):
        """Gives instancers copies of their own where what they copy is changed, or where they are and what they copy isn't."""
        moved = [Sdf.Path(entry["path"]) for entry in entries if "to" in entry or "place" in entry]
        # What stays in the world while what it is in moves gets another place too.
        entries = [entry for entry in entries if len(entry) > 1 or any(Sdf.Path(entry["path"]).HasPrefix(path) for path in moved)]
        for path, targets in self.instancers:
            changed = [target for target in targets if any(self._is_apart(path, target, Sdf.Path(entry["path"]), entry) for entry in entries)]
            if not changed or any(path.HasPrefix(entry["path"]) and entry.get("gone") for entry in entries):
                continue
            prim = self.writer.own_prim(path)
            now = []
            for target in targets:
                now.append(self._copy(prim, target) if target in changed else target)
            UsdGeom.PointInstancer(prim).GetPrototypesRel().SetTargets(now)
            self.keep(path)

    @staticmethod
    def _is_apart(instancer, target, entry, change):
        if instancer.HasPrefix(target):
            return False
        if instancer.HasPrefix(entry):
            return bool(change.get("look")) and not target.HasPrefix(entry)
        return target.HasPrefix(entry) or entry.HasPrefix(target)

    def _copy(self, instancer, target):
        path, number = instancer.GetPath().AppendChild(f"{target.name}Kind"), 2
        while self.stage.GetPrimAtPath(path):
            path, number = instancer.GetPath().AppendChild(f"{target.name}Kind{number}"), number + 1
        prim = self.stage.OverridePrim(path)
        prim.GetReferences().AddInternalReference(target)
        # The material that it has from what it was in.
        bound = UsdShade.MaterialBindingAPI(self.before.GetPrimAtPath(target)).ComputeBoundMaterial()[0]
        if bound and not UsdShade.MaterialBindingAPI(prim).ComputeBoundMaterial()[0]:
            UsdShade.MaterialBindingAPI.Apply(prim).Bind(UsdShade.Material(self.stage.GetPrimAtPath(bound.GetPath())))
        self.own[(str(instancer.GetPath()), str(target))] = path
        self._know(path, target)
        self._reach_out(path, target)
        return path

    def _know(self, path, target):
        """Remembers a new copy, also inside of what is made of the prim that it is in, and what is nested in it."""
        copies = [path, *(path.ReplacePrefix(source, made) for source in path.GetPrefixes() for made in self.made_of.get(source, ()))]
        nested = [(source, made) for source, mades in self.made_of.items() for made in mades if made.HasPrefix(target)]
        used = [(user, used) for user, used in self.users if user.HasPrefix(target)]
        for copy in copies:
            self.origins[copy] = target
            self.made_of.setdefault(target, {})[copy] = None
            for source, made in nested:
                self.made_of[source][made.ReplacePrefix(target, copy)] = None
            self.users.extend((user.ReplacePrefix(target, copy), other.ReplacePrefix(target, copy)) for user, other in used)

    def _reach_out(self, path, target):
        """A reference can't see out of what it refers to, so the materials that are elsewhere are bound again."""
        for prim in Usd.PrimRange(self.before.GetPrimAtPath(target), INSIDE):
            for relationship in prim.GetAuthoredRelationships():
                targets = relationship.GetTargets()
                if not relationship.GetName().startswith("material:binding") or not targets or all(other.HasPrefix(target) for other in targets):
                    continue
                inner = self.writer.own_prim(prim.GetPath().ReplacePrefix(target, path))
                if inner and inner.GetRelationship(relationship.GetName()).GetTargets() != [other.ReplacePrefix(target, path) for other in targets]:
                    UsdShade.MaterialBindingAPI.Apply(inner)
                    inner.CreateRelationship(relationship.GetName(), False).SetTargets([other.ReplacePrefix(target, path) for other in targets])

    def _original(self, path):
        found = self.before.GetPrimAtPath(path)
        made = None if found else next((made for made in reversed(path.GetPrefixes()) if made in self.origins), None)
        return self._original(path.ReplacePrefix(made, self.origins[made])) if made else found

    def keep(self, path):
        """Writes on all that is made of a prim what it was before, where that was just changed."""
        path = Sdf.Path(path)
        spec = self.writer.layer.GetPrimAtPath(path)
        if not spec or not self.made_of:
            return
        others = [path.ReplacePrefix(source, made) for source in path.GetPrefixes() for made in self.made_of.get(source, ())]
        if len(others) > MOST:
            self.writer.missed.add(path, f"The file makes {len(others)} other things of it, and they change with it")
            return
        for other in others:
            if other != path:
                self._keep(spec, other)

    def _keep(self, spec, path):
        was = self._original(path)
        if not was or not self.stage.GetPrimAtPath(path):
            return
        own = self.writer.layer.GetPrimAtPath(path)
        prim = self.writer.own_prim(path)
        if spec.HasInfo("active") and not (own and own.HasInfo("active")):
            prim.SetActive(was.IsActive())
        if spec.HasInfo("instanceable") and not (own and own.HasInfo("instanceable")):
            prim.SetInstanceable(was.IsInstanceable())
        if spec.HasInfo("displayName") and not (own and own.HasInfo("displayName")):
            prim.SetDisplayName(was.GetDisplayName() or was.GetName())
        for part in spec.properties:
            if own and part.name in own.properties:
                continue
            if part.name == "prototypes":
                self._keep_prototypes(prim, was.GetRelationship(part.name), spec.path)
            elif isinstance(part, Sdf.RelationshipSpec):
                self._keep_targets(prim, was.GetRelationship(part.name), part)
            elif not part.name.startswith("xformOp:"):
                self._keep_value(prim, was.GetAttribute(part.name), part)

    def _keep_prototypes(self, prim, was, instancer):
        """What is made of an instancer has the same copies in it, seen from where it is."""
        targets = []
        for target in was.GetTargets() if was else ():
            own = self.own.get((str(instancer), str(target.ReplacePrefix(prim.GetPath(), instancer))))
            targets.append(own.ReplacePrefix(instancer, prim.GetPath()) if own else target)
        UsdGeom.PointInstancer(prim).CreatePrototypesRel().SetTargets(targets)

    def _keep_targets(self, prim, was, part):
        relationship = prim.CreateRelationship(part.name, part.custom)
        targets = was.GetTargets() if was else []
        if not targets and part.name.startswith("material:binding"):
            # It can't be said that there is none, so it gets the one that it is seen with.
            original = self._original(prim.GetPath())
            bound = bound_material(original)
            targets = [bound.GetPath() if bound else self._keep_plain(prim.GetPath(), original)]
        relationship.SetTargets(targets)
        if part.HasInfo("bindMaterialAs"):
            relationship.SetMetadata("bindMaterialAs", (was.GetMetadata("bindMaterialAs") if was else None) or UsdShade.Tokens.weakerThanDescendants)

    def _keep_plain(self, path, original):
        """A material for something that had none. Where what is in it has several colors, each part gets its own."""
        parts = [inner for inner in Usd.PrimRange(original, INSIDE) if is_solid(inner) and not bound_material(inner)]
        first = self.writer.looks.plain(parts[0] if parts else original).GetPath()
        for part in parts:
            own = self.writer.looks.plain(part).GetPath()
            place = part.GetPath().ReplacePrefix(original.GetPath(), path)
            if own != first and place != path and (inner := self.writer.own_prim(place)):
                UsdShade.MaterialBindingAPI.Apply(inner).Bind(UsdShade.Material(self.stage.GetPrimAtPath(own)))
                self.keep(place)
        return first

    def _keep_value(self, prim, was, part):
        attribute = prim.CreateAttribute(part.name, part.typeName, part.custom)
        if not was or not was.HasAuthoredValue():
            # Where nothing is said a rule holds, but not where it is said that there is nothing.
            usual = prim.GetPrimDefinition().GetAttributeFallbackValue(part.name)
            if part.name == "inputs:shaping:cone:angle" and not was:
                usual = 180.0
            if usual is None:
                attribute.Block()
            else:
                attribute.Set(usual)
            return
        times = was.GetTimeSamples()
        for time in times or [Usd.TimeCode.Default()]:
            value = was.Get(time)
            if isinstance(value, Sdf.AssetPath):
                value = Sdf.AssetPath(self.writer.near(value.resolvedPath or value.path))
            if value is not None:
                attribute.Set(value, time)
