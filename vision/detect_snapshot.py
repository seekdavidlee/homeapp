"""Read a snapshot from stdin and write a JPEG with YOLO11n detections to stdout."""

import ast
import sys
import time

import cv2
import numpy as np
import onnxruntime as ort


def detect(image, model):
    session = ort.InferenceSession(model, providers=["CPUExecutionProvider"])
    names = ast.literal_eval(session.get_modelmeta().custom_metadata_map["names"])
    source = session.get_inputs()[0]
    _, _, height, width = source.shape
    h, w = image.shape[:2]
    scale = min(width / w, height / h)
    nw, nh = round(w * scale), round(h * scale)
    dx, dy = (width - nw) // 2, (height - nh) // 2
    canvas = np.full((height, width, 3), 114, dtype=np.uint8)
    canvas[dy:dy + nh, dx:dx + nw] = cv2.resize(image, (nw, nh))
    blob = cv2.dnn.blobFromImage(canvas, 1 / 255.0, swapRB=True)

    start = time.perf_counter()
    results = session.run(None, {source.name: blob})[0]
    elapsed = (time.perf_counter() - start) * 1000
    print(f"CPU inference: {elapsed:.1f} ms", file=sys.stderr)
    if results.ndim != 3 or results.shape[0] != 1 or results.shape[2] != 6:
        raise ValueError(f"Expected YOLO detections with NMS, got {results.shape}")

    detections = results[0][results[0, :, 4] >= 0.25]
    print(f"Objects detected: {len(detections)}", file=sys.stderr)
    for x1, y1, x2, y2, score, class_id in detections:
        # Undo letterboxing before drawing on the original snapshot.
        left, right = np.clip((np.array([x1, x2]) - dx) * w / nw, 0, w - 1).astype(int)
        top, bottom = np.clip((np.array([y1, y2]) - dy) * h / nh, 0, h - 1).astype(int)
        label = f"{names[int(class_id)]} {score:.0%}"
        print(label, file=sys.stderr)
        cv2.rectangle(image, (left, top), (right, bottom), (0, 255, 0), 3)
        cv2.putText(image, label, (left, max(25, top - 8)),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 255, 0), 2)


if __name__ == "__main__":
    image = cv2.imdecode(np.frombuffer(sys.stdin.buffer.read(), np.uint8), cv2.IMREAD_COLOR)
    if image is None:
        raise ValueError("Cannot decode snapshot")
    detect(image, sys.argv[1])
    success, jpeg = cv2.imencode(".jpg", image)
    if not success:
        raise RuntimeError("Cannot encode annotated snapshot")
    sys.stdout.buffer.write(jpeg)
