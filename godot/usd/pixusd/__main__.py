"""What the app starts: one command, and one line of JSON for each thing that it says.

    python -I pixusd read FILE FOLDER [--parts] [--most NUMBER] [--kinds KINDS]
    python -I pixusd write EDITS
    python -I pixusd material FILE FOLDER KINDS
"""

import _thread
import argparse
import json
import os
import sys
import threading

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def say(**what):
    sys.stdout.write(json.dumps(what) + "\n")
    sys.stdout.flush()


def main():
    parser = argparse.ArgumentParser(prog="pixusd")
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("about")
    read = commands.add_parser("read")
    read.add_argument("file")
    read.add_argument("folder")
    read.add_argument("--parts", action="store_true")
    read.add_argument("--most", type=int, default=480)
    read.add_argument("--kinds")
    write = commands.add_parser("write")
    write.add_argument("edits")
    write.add_argument("--kinds")
    material = commands.add_parser("material")
    material.add_argument("file")
    material.add_argument("folder")
    material.add_argument("kinds")
    chosen = parser.parse_args()

    from pxr import Tf, Usd

    from pixusd import ENDING, VERSION, networks, reader, writer

    def wait_for_the_end():
        # The app holds this open. When it closes it or is gone itself, the work ends as if someone had pressed Ctrl+C, and cleans up.
        while sys.stdin.buffer.raw.read(4096):
            pass
        with ENDING:
            _thread.interrupt_main()

    progress = lambda done, total, words: say(done=done, total=total, words=words)
    try:
        if chosen.command != "about":
            threading.Thread(target=wait_for_the_end, daemon=True).start()
        if chosen.command == "about":
            say(result={"version": VERSION, "usd": ".".join(str(part) for part in Usd.GetVersion()[1:])})
        elif chosen.command == "read":
            say(result=reader.read(chosen.file, chosen.folder, chosen.parts, max(1, chosen.most), progress, networks.described(chosen.kinds) if chosen.kinds else None))
        elif chosen.command == "write":
            say(result=writer.write(chosen.edits, progress, networks.described(chosen.kinds) if chosen.kinds else None))
        elif chosen.command == "material":
            say(result=networks.read(chosen.file, chosen.folder, networks.described(chosen.kinds)))
    except (reader.Unreadable, networks.Unknown) as error:
        say(error=str(error))
        return 2
    except RecursionError:
        print("Pixapillars: This file is nested too deeply.", file=sys.stderr)
        return 3
    except KeyboardInterrupt:
        return 4
    except (OSError, MemoryError, Tf.ErrorException) as error:
        say(error=reader.first_line(error) or "The file can't be read.")
        return 3
    return 0


if __name__ == "__main__":
    sys.exit(main())
