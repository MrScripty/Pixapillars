"""What a file has that the app can't show. All of it stays in the file."""


class Missing:
    MOST = 2000

    def __init__(self):
        self.list = []
        self.seen = set()

    def add(self, path, words, kind="left out"):
        """Kinds are "left out", "approximated", "moving" and "gone"."""
        entry = (str(path), words)
        if entry not in self.seen and len(self.list) < self.MOST:
            self.seen.add(entry)
            self.list.append({"path": entry[0], "words": words, "kind": kind})
