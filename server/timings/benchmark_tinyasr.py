"""Bounded, low-priority native-engine trial on an existing WAV fixture."""
import argparse
import ctypes
import json
import os
import time
from pathlib import Path


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--models', required=True)
    parser.add_argument('--audio', required=True)
    parser.add_argument('--output', required=True)
    parser.add_argument('--language', default='ru', choices=['ru', 'en', 'uk'])
    args = parser.parse_args()
    for key in ('OMP_NUM_THREADS', 'MKL_NUM_THREADS', 'OPENBLAS_NUM_THREADS'):
        os.environ[key] = '1'
    if os.name == 'nt':
        ctypes.windll.kernel32.GetCurrentProcess.restype = ctypes.c_void_p
        ctypes.windll.kernel32.SetPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
        ctypes.windll.kernel32.SetPriorityClass(ctypes.windll.kernel32.GetCurrentProcess(), 0x4000)
    import numpy as np
    from scipy.io import wavfile
    from tinyasr_engine import TinyAsr
    rate, samples = wavfile.read(args.audio)
    if np.issubdtype(samples.dtype, np.integer):
        info = np.iinfo(samples.dtype)
        midpoint = (info.max + 1)/2 if info.min == 0 else 0
        samples = (samples.astype(np.float32) - midpoint) / max(abs(info.min), info.max + 1 - midpoint)
    samples = samples[:12*rate]
    if samples.ndim > 1:
        samples = samples.mean(axis=1)
    samples = np.ascontiguousarray(samples, dtype=np.float32)
    if rate != 16000:
        import math
        from scipy.signal import resample_poly
        divisor = math.gcd(rate, 16000)
        samples = np.ascontiguousarray(resample_poly(samples, 16000//divisor, rate//divisor), dtype=np.float32)
        rate = 16000
    started = time.monotonic()
    engine = TinyAsr(args.models)
    loaded = time.monotonic() - started
    engine.api.tinyasr_set_threads(engine.handle, 1)
    try:
        started = time.monotonic()
        words = engine.transcribe(samples, args.language)
        elapsed = time.monotonic() - started
    finally:
        engine.close()
    result = {'audioSeconds':len(samples)/rate, 'loadSeconds':round(loaded,3),
              'recognitionSeconds':round(elapsed,3), 'words':words,
              'engine':'tinyasr', 'language':args.language, 'threads':1}
    Path(args.output).write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({k:v for k,v in result.items() if k != 'words'}))


if __name__ == '__main__':
    main()
