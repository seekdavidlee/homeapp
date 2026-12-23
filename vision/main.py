"""HomeApp Vision runtime checks. Run with uvicorn main:app."""

import av
import cv2
import numpy
import onnxruntime
from fastapi import FastAPI

app = FastAPI(title="HomeApp Vision")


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
