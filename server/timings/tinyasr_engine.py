"""Optional native ASR first pass; unmatched lyrics retain forced alignment."""
import ctypes as C
import json
import os
from pathlib import Path
from alignment import normalized
from word_policy import accepted_words


class TinyAsr:
    def __init__(self, folder):
        folder = Path(folder)
        self.api = C.CDLL(str(folder / ('tinyasr.dll' if os.name == 'nt' else 'libtinyasr.so')))
        api = self.api
        api.tinyasr_load.argtypes = [C.c_void_p, C.c_size_t, C.c_void_p, C.c_size_t, C.c_char_p, C.c_size_t]
        api.tinyasr_load.restype = C.c_void_p
        api.tinyasr_set_threads.argtypes = [C.c_void_p, C.c_uint32]
        api.tinyasr_set_threads.restype = None
        api.tinyasr_file_new.argtypes = [C.c_void_p, C.POINTER(C.c_float), C.c_size_t, C.c_char_p, C.c_uint32]
        api.tinyasr_file_new.restype = C.c_void_p
        api.tinyasr_file_next.argtypes = [C.c_void_p]
        api.tinyasr_file_next.restype = C.c_char_p
        api.tinyasr_file_free.argtypes = [C.c_void_p]
        api.tinyasr_file_free.restype = None
        api.tinyasr_free.argtypes = [C.c_void_p]
        api.tinyasr_free.restype = None
        model, vad = (folder / 'model.tzf').read_bytes(), (folder / 'silero_vad.onnx').read_bytes()
        a, v, error = C.create_string_buffer(model), C.create_string_buffer(vad), C.create_string_buffer(1024)
        self.handle = api.tinyasr_load(a, len(model), v, len(vad), error, len(error))
        if not self.handle:
            raise RuntimeError(error.value.decode('utf-8', errors='replace'))
        api.tinyasr_set_threads(self.handle, 2)

    def close(self):
        if self.handle:
            self.api.tinyasr_free(self.handle)
            self.handle = None

    def align(self, samples, lines, offset, language):
        return match_lines(lines, self.transcribe(samples, language), offset)

    def transcribe(self, samples, language):
        if language not in ('ru', 'en', 'uk') or len(samples) > 30 * 16000:
            return []
        import numpy as np
        pcm = np.ascontiguousarray(samples, dtype=np.float32)
        session = self.api.tinyasr_file_new(self.handle, pcm.ctypes.data_as(C.POINTER(C.c_float)), len(pcm), language.encode(), 1)
        if not session:
            raise RuntimeError('tinyasr session unavailable')
        words = []
        try:
            while True:
                value = self.api.tinyasr_file_next(session)
                if not value:
                    break
                batch = json.loads(value)
                if not isinstance(batch, list):
                    raise ValueError('invalid tinyasr word batch')
                words.extend(batch)
        finally:
            self.api.tinyasr_file_free(session)
        return words


def match_lines(lines, words, offset):
    """Require exact token order to avoid assigning another repeated phrase."""
    result = []
    for line in lines:
        tokens = [normalized(t) for t in line['text'].split() if normalized(t)]
        raw = [w for w in words if normalized(str(w.get('text', '')))
               and line['start'] - .15 <= float(w['start']) + offset
               and float(w['end']) + offset <= line['end'] + .15]
        if not tokens or tokens != [normalized(w['text']) for w in raw]:
            continue
        accepted = accepted_words(line, {'words': [dict(word=w['text'], start=w['start'], end=w['end']) for w in raw]}, offset)
        if len(accepted) == len(tokens):
            result.append({**line, 'words': accepted})
    return result


class OptionalFirstPass:
    def __init__(self, folder, fallback):
        self.folder, self.fallback = folder, fallback
        self.engine = None
        self.failed = False

    def align(self, samples, lines, offset, language):
        if not self.failed and language in ('ru', 'en', 'uk'):
            try:
                if self.engine is None:
                    self.engine = TinyAsr(self.folder)
                rows = self.engine.align(samples, lines, offset, language)
                if len(rows) == len(lines):
                    return rows
            except (OSError, ValueError, RuntimeError, KeyError, TypeError):
                self.failed = True
        return self.fallback.align(samples, lines, offset, language)
