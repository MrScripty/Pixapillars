"""Reads and writes Universal Scene Description for Pixapillars, with OpenUSD."""

import threading

VERSION = 1
# Held while files go to their last place, so that a stop comes before that or after it.
ENDING = threading.Lock()
