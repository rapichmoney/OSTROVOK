import runpy
import sys
from pathlib import Path

root=Path(__file__).resolve().parent
sys.stdout=(root/"service.out.log").open("a",encoding="utf-8",buffering=1)
sys.stderr=(root/"service.err.log").open("a",encoding="utf-8",buffering=1)
runpy.run_path(str(root/"metadata_server.py"),run_name="__main__")
