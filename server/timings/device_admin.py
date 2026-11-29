"""Local administrator tool; there is no public device-management HTTP endpoint."""
import argparse
import json
import os
import re
from pathlib import Path
from device_auth import DeviceRegistry

parser=argparse.ArgumentParser()
parser.add_argument("action",choices=("list","revoke","restore"))
parser.add_argument("device",nargs="?")
args=parser.parse_args()
root=Path(os.environ.get("OSTROVOK_TIMING_ROOT",str(Path(__file__).resolve().parent)))
registry=DeviceRegistry(root/"data")
if args.action=="list":
    with registry.db() as db:
        rows=db.execute("SELECT id,revoked,created,seen FROM devices ORDER BY seen DESC").fetchall()
    print(json.dumps([{"id":row[0],"revoked":bool(row[1]),"created":row[2],"lastSeen":row[3]} for row in rows]))
else:
    if not args.device or not re.fullmatch(r"[0-9a-f]{64}",args.device):parser.error("A valid device ID is required")
    print(json.dumps({"changed":registry.revoke(args.device,args.action=="revoke")}))
