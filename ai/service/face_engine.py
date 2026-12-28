import os

import cv2
import numpy as np
import openvino as ov


class FaceEngine:
    def __init__(self):
        root = os.path.abspath(os.environ.get("AI_MODEL_DIR", "../models"))
        detector_path = os.path.join(root, "face_detection_yunet_2023mar.onnx")
        recognizer_path = os.path.join(root, "arcfaceresnet100-8.onnx")
        for path in (detector_path, recognizer_path):
            if not os.path.isfile(path):
                raise RuntimeError(f"Required face model is missing: {path}. Run download_models.py first.")

        self.detector = cv2.FaceDetectorYN.create(detector_path, "", (320, 320), 0.85, 0.3, 5000)
        core = ov.Core()
        model = core.read_model(recognizer_path)
        self.recognizer = core.compile_model(model, "CPU")
        self.input = self.recognizer.input(0)
        self.output = self.recognizer.output(0)
        self.target_landmarks = np.array(
            [[38.2946, 51.6963], [73.5318, 51.5014], [56.0252, 71.7366], [41.5493, 92.3655], [70.7299, 92.2041]],
            dtype=np.float32,
        )

    def embed_faces(self, image: np.ndarray) -> list[list[float]]:
        height, width = image.shape[:2]
        if width < 32 or height < 32 or width * height > 40_000_000:
            raise ValueError("Image dimensions are outside the supported range")
        self.detector.setInputSize((width, height))
        found, faces = self.detector.detect(image)
        if found != 1 or faces is None:
            return []
        results = []
        for face in faces[:20]:
            points = face[4:14].reshape(5, 2).astype(np.float32)
            transform, _ = cv2.estimateAffinePartial2D(points, self.target_landmarks, method=cv2.LMEDS)
            if transform is None:
                continue
            aligned = cv2.warpAffine(image, transform, (112, 112), borderValue=(0, 0, 0))
            tensor = (aligned.astype(np.float32) - 127.5) / 127.5
            tensor = np.transpose(tensor, (2, 0, 1))[None, ...]
            raw = np.asarray(self.recognizer({self.input: tensor})[self.output]).reshape(-1).astype(np.float32)
            norm = float(np.linalg.norm(raw))
            if norm > 0:
                results.append((raw / norm).tolist())
        return results
