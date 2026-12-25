"""HomeApp Vision. Run with uvicorn main:app."""

import asyncio
import os
import secrets
import time
from contextlib import asynccontextmanager

os.environ["OPENCV_IO_MAX_IMAGE_PIXELS"] = "12000000"

import av
import cv2
import numpy
import onnxruntime
from fastapi import FastAPI, HTTPException, Request
from starlette.concurrency import run_in_threadpool

MAX_BYTES = 2_000_000
SIZE = 416
STRIDES = (8, 16, 32)
GRID = numpy.concatenate([
    numpy.indices((SIZE // stride, SIZE // stride))[::-1].reshape(2, -1).T
    for stride in STRIDES
])
SCALES = numpy.repeat(STRIDES, [(SIZE // stride)**2 for stride in STRIDES])[:, None]


@asynccontextmanager
async def lifespan(app: FastAPI):
    token = os.environ.get("VISION_TOKEN", "")
    if not 32 <= len(token) <= 256 or not token.isascii() or not token.isprintable() or " " in token:
        raise RuntimeError("Set VISION_TOKEN to 32-256 printable non-space ASCII characters.")
    app.state.authorization = f"Bearer {token}".encode()
    app.state.busy = asyncio.Lock()
    options = onnxruntime.SessionOptions()
    options.intra_op_num_threads = 2
    app.state.model = onnxruntime.InferenceSession(
        "yolox_tiny.onnx", options, providers=["CPUExecutionProvider"]
    )
    yield


app = FastAPI(title="HomeApp Vision", lifespan=lifespan)


def authorize(request: Request):
    if not secrets.compare_digest(request.headers.get("authorization", "").encode(), app.state.authorization):
        raise HTTPException(401, "Invalid Vision token")


@app.get("/ready")
def ready(request: Request):
    authorize(request)
    return {"model": "yolox_tiny"}


def infer(data: bytearray):
    try:
        image = cv2.imdecode(numpy.frombuffer(data, numpy.uint8), cv2.IMREAD_COLOR)
    except cv2.error:
        image = None
    if image is None:
        raise HTTPException(400, "Invalid or oversized JPEG")
    height, width = image.shape[:2]
    scale = SIZE / max(width, height)
    w, h = max(1, int(width * scale)), max(1, int(height * scale))
    padded = numpy.full((SIZE, SIZE, 3), 114, dtype=numpy.float32)
    padded[:h, :w] = cv2.resize(image, (w, h))
    started = time.perf_counter()
    rows = app.state.model.run(None, {"images": padded.transpose(2, 0, 1)[None]})[0][0]
    elapsed = (time.perf_counter() - started) * 1000

    # COCO class 0 is person. Decode only plausible person boxes, preserving
    # the model's winning class when another object has a higher score.
    scores = rows[:, 4] * rows[:, 5]
    candidates = numpy.flatnonzero(scores >= 0.1)
    candidates = candidates[rows[candidates, 5:].argmax(axis=1) == 0]
    if not candidates.size:
        return {"detections": [], "inferenceMs": elapsed}
    scores = scores[candidates]
    boxes = rows[candidates, :4]
    boxes[:, :2] += GRID[candidates]
    boxes[:, 2:] = numpy.exp(boxes[:, 2:])
    boxes *= SCALES[candidates] / scale
    boxes[:, :2] -= boxes[:, 2:] / 2
    keep = cv2.dnn.NMSBoxes(boxes.tolist(), scores.tolist(), 0.0, 0.45)
    detections = []
    for i in keep[:100]:
        x, y, bw, bh = boxes[i].tolist()
        left, top, right, bottom = max(0, x), max(0, y), min(width, x + bw), min(height, y + bh)
        if left < right and top < bottom:
            detections.append({"label": "person", "confidence": float(scores[i]),
                               "box": [left, top, right, bottom]})
    return {"detections": detections, "inferenceMs": elapsed}


@app.post("/detect")
async def detect(request: Request):
    authorize(request)
    if request.headers.get("content-type") != "image/jpeg":
        raise HTTPException(415, "Expected image/jpeg")
    if app.state.busy.locked():
        raise HTTPException(503, "Vision busy")
    async with app.state.busy:
        data = bytearray()
        try:
            async with asyncio.timeout(5):
                async for chunk in request.stream():
                    if len(data) + len(chunk) > MAX_BYTES:
                        raise HTTPException(413, "JPEG too large")
                    data.extend(chunk)
        except TimeoutError:
            raise HTTPException(408, "Upload timed out") from None
        if not data.startswith(b"\xff\xd8\xff") or not data.endswith(b"\xff\xd9"):
            raise HTTPException(400, "Expected JPEG")
        return await run_in_threadpool(infer, data)


@app.get("/")
def root() -> dict[str, str]:
    return {"service": app.title}


@app.get("/health")
def health() -> dict[str, str | list[str]]:
    """Report loaded libraries and available inference providers."""
    return {
        "status": "healthy",
        "opencv": cv2.__version__,
        "numpy": numpy.__version__,
        "onnxruntime": onnxruntime.__version__,
        "pyav": av.__version__,
        "providers": onnxruntime.get_available_providers(),
    }
