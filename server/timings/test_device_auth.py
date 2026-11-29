import json
import tempfile
import unittest
import time
from pathlib import Path
from device_auth import DeviceRegistry,AccessDenied
from test_metadata_api import Signer


class DeviceLimits(unittest.TestCase):
    def setUp(self):
        now=time.time()
        self.temp=tempfile.TemporaryDirectory();self.registry=DeviceRegistry(Path(self.temp.name),clock=lambda:now);self.signer=Signer()
        self.body=json.dumps({"publicKey":__import__("base64").b64encode(self.signer.public).decode()}).encode()
    def tearDown(self):self.temp.cleanup()
    def register(self,address="test-ip"):
        return self.registry.authenticate("POST","/v1/devices/register",self.signer.headers("/v1/devices/register",self.body),self.body,address,self.signer.public)
    def test_registration_is_idempotent(self):
        self.assertEqual(self.register(),self.register())
        with self.registry.db() as db:self.assertEqual(db.execute("SELECT COUNT(*) FROM devices").fetchone()[0],1)
    def test_changing_registration_public_key_is_rejected(self):
        self.register()
        with self.assertRaises(AccessDenied):self.registry.authenticate("POST","/v1/devices/register",self.signer.headers("/v1/devices/register",self.body),self.body,"test-ip",Signer().public)
    def test_computations_have_per_device_quotas(self):
        device=self.register()
        for _ in range(60):self.registry.allow_computation(device,"test-ip")
        with self.assertRaises(AccessDenied) as error:self.registry.allow_computation(device,"test-ip")
        self.assertEqual(error.exception.status,429)
    def test_bad_authentication_attempts_are_rate_limited(self):
        for _ in range(120):
            with self.assertRaises(AccessDenied):self.registry.authenticate("POST","/v1/resolve",{},b"{}","bad-ip")
        with self.assertRaises(AccessDenied) as error:self.registry.authenticate("POST","/v1/resolve",{},b"{}","bad-ip")
        self.assertEqual(error.exception.status,429)
    def test_restoring_device_does_not_change_its_key(self):
        device=self.register();self.registry.revoke(device)
        with self.assertRaises(AccessDenied):self.register()
        self.registry.revoke(device,False)
        self.assertEqual(self.register(),device)


if __name__=="__main__":unittest.main()
