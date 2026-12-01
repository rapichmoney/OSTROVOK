"""Resolve only the repository's current complete local snapshot, without HTTP."""
import re
from pathlib import Path


def cached_snapshot(cache,repository,required,weights,required_any=()):
    folder=Path(cache)/('models--'+repository.replace('/','--'))
    try:
        revision=(folder/'refs/main').read_text(encoding='utf-8').strip()
        if not re.fullmatch('[a-f0-9]{40}',revision):return None
        snapshot=folder/'snapshots'/revision
        if not snapshot.resolve().is_relative_to(folder.resolve()):return None
        present=lambda name:(snapshot/name).is_file() and (snapshot/name).stat().st_size>0
        if not all(present(name) for name in required) or not any(present(name) for name in weights):return None
        if any(not any(present(name) for name in group) for group in required_any):return None
        return str(snapshot)
    except (OSError,ValueError):return None
