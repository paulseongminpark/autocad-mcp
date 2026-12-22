import sys
from pathlib import Path

LAB = Path(__file__).resolve().parent
ROOT = LAB.parent

for place in (ROOT / "tools", LAB):
    if str(place) not in sys.path:
        sys.path.insert(0, str(place))
