"""MaterialX files that a stage refers to. OpenUSD can't read them here, so the helper does that itself."""

import os

from pxr import Ar, Sdf, Tf

from . import networks

MARK = "pixapillars"
LARGEST = 32 << 20


def bring_in(stage, folder):
    """Puts something in the place of each MaterialX file that has its materials, which only say where they are from.

    That changes what is in memory. None of it is ever saved.
    """
    if not any(".mtlx@" in str(error).lower() or ".mtlx:" in str(error).lower() for error in stage.GetCompositionErrors()):
        return
    made = {}
    with Sdf.ChangeBlock():
        for layer in stage.GetUsedLayers():
            found = []
            layer.Traverse(Sdf.Path.absoluteRootPath, lambda path: found.append(path) if path.IsPrimPath() or path.IsPrimVariantSelectionPath() else None)
            for path in found:
                spec = layer.GetPrimAtPath(path)
                for edits in (spec.referenceList, spec.payloadList) if spec else ():
                    if any(item.assetPath.lower().endswith(".mtlx") for item in edits.GetAddedOrExplicitItems()):
                        layer.SetPermissionToSave(False)
                        edits.ModifyItemEdits(lambda item, layer=layer: _instead(item, layer, folder, made))


def _instead(item, layer, folder, made):
    if not item.assetPath.lower().endswith(".mtlx"):
        return item
    path = str(Ar.GetResolver().Resolve(layer.ComputeAbsolutePath(item.assetPath)))
    if path not in made:
        made[path] = _stand_in(path, os.path.join(folder, f"materials-{len(made) + 1}.usda")) if path else None
    if not made[path]:
        return item
    kind = type(item)
    return kind(made[path], item.primPath, item.layerOffset)


def _stand_in(path, to):
    try:
        document = open_asset(path)
    except networks.Unknown:
        return None
    layer = Sdf.Layer.CreateNew(to)
    layer.defaultPrim = "MaterialX"
    Sdf.CreatePrimInLayer(layer, "/MaterialX/Materials")
    for node, _ in networks.materials_of(document):
        spec = Sdf.CreatePrimInLayer(layer, f"/MaterialX/Materials/{Tf.MakeValidIdentifier(node.getName())}")
        spec.specifier, spec.typeName = Sdf.SpecifierDef, "Material"
        spec.customData = {MARK: {"file": path, "material": node.getName()}}
    for spec in (layer.GetPrimAtPath("/MaterialX"), layer.GetPrimAtPath("/MaterialX/Materials")):
        spec.specifier, spec.typeName = Sdf.SpecifierDef, "Scope"
    layer.Save()
    return to


def open_asset(path):
    """A MaterialX file from the disk or from a package."""
    if os.path.isfile(path):
        return networks.open_file(path)
    asset = Ar.GetResolver().OpenAsset(Ar.ResolvedPath(path))
    if not asset or not 0 < asset.GetSize() <= LARGEST:
        raise networks.Unknown("The file isn't there")
    try:
        return networks.open_text(bytes(asset.GetBuffer()).decode())
    except UnicodeDecodeError as error:
        raise networks.Unknown("The file isn't one of MaterialX") from error


def source_of(material):
    """The file that a material is from and its name there, or None when it is described in the stage."""
    mark = material.GetPrim().GetCustomDataByKey(MARK)
    return (str(mark["file"]), str(mark["material"])) if isinstance(mark, dict) and "file" in mark and "material" in mark else None


def finder(path):
    """Finds the images that a MaterialX file names from where it is."""

    def find(asset, _):
        whole = Ar.GetResolver().CreateIdentifier(asset, Ar.ResolvedPath(path))
        return networks.File(asset if "<UDIM>" not in asset else whole, str(Ar.GetResolver().Resolve(whole)))

    return find
