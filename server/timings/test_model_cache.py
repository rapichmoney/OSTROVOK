import tempfile,unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
from model_cache import cached_snapshot


class LocalModelCache(unittest.TestCase):
    def setUp(self):
        self.temporary=tempfile.TemporaryDirectory();self.addCleanup(self.temporary.cleanup)
        self.cache=Path(self.temporary.name);self.repository='Fixture/model';self.revision='a'*40
        self.folder=self.cache/'models--Fixture--model';(self.folder/'refs').mkdir(parents=True)
        (self.folder/'refs/main').write_text(self.revision)
        self.snapshot=self.folder/'snapshots'/self.revision;self.snapshot.mkdir(parents=True)
        for name in ('config.json','tokenizer.json','model.bin'):(self.snapshot/name).write_text('{}')

    def resolve(self):return cached_snapshot(self.cache,self.repository,('config.json','tokenizer.json'),('model.bin',))

    def test_current_complete_snapshot_is_used_without_enumerating_other_revisions(self):
        other=self.folder/'snapshots'/('b'*40);other.mkdir();(other/'model.bin').write_text('different weights')
        self.assertEqual(self.resolve(),str(self.snapshot))

    def test_incomplete_or_empty_model_keeps_the_standard_download_path(self):
        (self.snapshot/'model.bin').write_bytes(b'');self.assertIsNone(self.resolve())
        (self.snapshot/'model.bin').write_bytes(b'weights');(self.snapshot/'tokenizer.json').unlink();self.assertIsNone(self.resolve())

    def test_missing_or_invalid_reference_does_not_guess_a_revision(self):
        ref=self.folder/'refs/main';ref.write_text('../outside');self.assertIsNone(self.resolve())
        ref.unlink();self.assertIsNone(self.resolve())

    def test_repository_identity_is_part_of_cache_selection(self):
        self.assertIsNone(cached_snapshot(self.cache,'Other/model',('config.json',),('model.bin',)))

    def test_converter_vocabulary_formats_are_checked_before_selecting_a_snapshot(self):
        resolve=lambda:cached_snapshot(self.cache,self.repository,('config.json',),('model.bin',),required_any=(('vocabulary.json','vocabulary.txt'),))
        self.assertIsNone(resolve());(self.snapshot/'vocabulary.txt').write_text('token')
        self.assertEqual(resolve(),str(self.snapshot))

    def test_baseline_loader_receives_the_local_path_with_the_same_compute_settings(self):
        import alignment
        calls=[]
        module=SimpleNamespace(load_faster_whisper=lambda *args,**kwargs:calls.append((args,kwargs)) or object())
        with patch.dict('sys.modules',{'torch':SimpleNamespace(),'stable_whisper':module}),patch('alignment.configure_threads'),patch('model_cache.cached_snapshot',return_value=str(self.snapshot)):
            alignment.Aligner(self.cache)
        args,kwargs=calls[0];self.assertEqual(args,(str(self.snapshot),))
        self.assertEqual((kwargs['compute_type'],kwargs['cpu_threads'],kwargs['num_workers']),('int8',2,1))

    def test_acoustic_loader_keeps_cpu_and_the_official_aligner_when_using_cached_weights(self):
        from acoustic_refinement import AcousticRefiner
        calls=[];model=object();aligner=object();metadata={'dictionary':{'a':0}}
        whisperx=SimpleNamespace(load_align_model=lambda *args,**kwargs:calls.append((args,kwargs)) or (model,metadata))
        torchaudio=SimpleNamespace(pipelines=SimpleNamespace(MMS_FA=SimpleNamespace(get_aligner=lambda:aligner)))
        with patch.dict('sys.modules',{'torchaudio':torchaudio,'whisperx':whisperx}),patch('acoustic_refinement.configure_threads'),patch('model_cache.cached_snapshot',return_value=str(self.snapshot)):
            loaded=AcousticRefiner(self.cache).load()
        self.assertEqual(loaded,(model,metadata['dictionary'],aligner))
        self.assertEqual(calls[0][0],('ru','cpu'));self.assertEqual(calls[0][1]['model_name'],str(self.snapshot))
