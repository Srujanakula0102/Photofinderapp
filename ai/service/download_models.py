from pathlib import Path
from urllib.request import urlretrieve

root = Path(__file__).resolve().parents[1] / "models"
root.mkdir(parents=True, exist_ok=True)
models = {
    "face_detection_yunet_2023mar.onnx": "https://media.githubusercontent.com/media/opencv/opencv_zoo/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx",
    "arcfaceresnet100-8.onnx": "https://storage.openvinotoolkit.org/repositories/open_model_zoo/public/2022.1/face-recognition-resnet100-arcface-onnx/arcfaceresnet100-8.onnx",
}
for filename, url in models.items():
    target = root / filename
    if target.exists() and target.stat().st_size > 1024 * 1024:
        print(f"Already present: {target.name}")
        continue
    print(f"Downloading {filename}; this may take several minutes.")
    temporary = target.with_suffix(target.suffix + ".download")
    urlretrieve(url, temporary)
    if temporary.stat().st_size < 100_000:
        temporary.unlink(missing_ok=True)
        raise RuntimeError(f"Downloaded model file is unexpectedly small: {filename}")
    temporary.replace(target)
    print(f"Saved {target}")
