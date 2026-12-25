import os
import secrets
import unittest
from unittest.mock import patch

from fastapi.testclient import TestClient

from main import MAX_BYTES, app, cv2, numpy


class DetectionTests(unittest.TestCase):
    def setUp(self):
        token = secrets.token_hex(32)
        self.enterContext(patch.dict(os.environ, VISION_TOKEN=token))
        self.model = self.enterContext(patch("main.onnxruntime.InferenceSession"))
        self.client = self.enterContext(TestClient(app))
        self.headers = {"authorization": f"Bearer {token}", "content-type": "image/jpeg"}

    def test_request_limits_before_inference(self):
        self.assertEqual(self.client.get("/ready").status_code, 401)
        self.assertEqual(self.client.get("/ready", headers=self.headers).status_code, 200)
        self.assertEqual(self.client.post("/detect").status_code, 401)
        for data, status in [(b"bad", 400), (b"\xff\xd8\xff\xff\xd9", 400), (bytes(MAX_BYTES + 1), 413)]:
            response = self.client.post("/detect", headers=self.headers, content=data)
            self.assertEqual(response.status_code, status)
        self.model.return_value.run.assert_not_called()

    def test_model_reuse_and_coordinates(self):
        jpeg = cv2.imencode(".jpg", numpy.zeros((208, 208, 3), numpy.uint8))[1].tobytes()
        for _ in range(2):
            rows = numpy.zeros((1, 3549, 85), numpy.float32)
            rows[0, 0, :6] = [2, 3, 0, 0, 0.75, 0.8]
            rows[0, 1, :7] = [5, 6, 0, 0, 1, 0.7, 0.95]
            self.model.return_value.run.return_value = [rows]
            response = self.client.post("/detect", headers=self.headers, content=jpeg)
            self.assertEqual(response.status_code, 200)
            body = response.json()
            self.assertGreaterEqual(body["inferenceMs"], 0)
            detection, = body["detections"]
            self.assertEqual(detection["label"], "person")
            self.assertAlmostEqual(detection["confidence"], 0.6)
            self.assertEqual(detection["box"], [6, 10, 10, 14])
        self.model.assert_called_once()

    def test_non_person_does_not_trigger_motion(self):
        jpeg = cv2.imencode(".jpg", numpy.zeros((208, 208, 3), numpy.uint8))[1].tobytes()
        rows = numpy.zeros((1, 3549, 85), numpy.float32)
        rows[0, 0, :7] = [2, 3, 0, 0, 1, 0, 1]
        self.model.return_value.run.return_value = [rows]
        response = self.client.post("/detect", headers=self.headers, content=jpeg)
        self.assertEqual(response.json()["detections"], [])
