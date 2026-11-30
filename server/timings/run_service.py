import runpy
import sys
import os
from pathlib import Path

root=Path(__file__).resolve().parent
for name in ("OMP_NUM_THREADS","MKL_NUM_THREADS","OPENBLAS_NUM_THREADS"):
    os.environ[name]="2"
logs=root/"data/logs"
logs.mkdir(parents=True,exist_ok=True)
sys.stdout=(logs/"service.out.log").open("a",encoding="utf-8",buffering=1)
sys.stderr=(logs/"service.err.log").open("a",encoding="utf-8",buffering=1)
runpy.run_path(str(root/"metadata_server.py"),run_name="__main__")
