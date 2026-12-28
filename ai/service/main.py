import hmac
import os
from contextlib import asynccontextmanager

import cv2
import numpy as np
from fastapi import FastAPI, File, Header, HTTPException, UploadFile
from pydantic import BaseModel

from face_engine import FaceEngine

MAX_IMAGE_BYTES = 5 * 1024 * 1024
API_KEY = os.environ.get("AI_API_KEY", "")
engine: FaceEngine | None = None


class EmbeddingResult(BaseModel):
    embeddings: list[list[float]]


@asynccontextmanager
async def lifespan(_: FastAPI):
    global engine
    engine = FaceEngine()
    yield
    engine = None


app = FastAPI(title="PhotosFinder Face Service", docs_url=None, redoc_url=None, lifespan=lifespan)


@app.get("/health")
def health():
    return {"status": "ok", "modelLoaded": engine is not None}


@app.post("/v1/embeddings", response_model=EmbeddingResult)
async def embeddings(file: UploadFile = File(...), x_ai_api_key: str | None = Header(default=None)):
    if not API_KEY or not x_ai_api_key or not hmac.compare_digest(API_KEY, x_ai_api_key):
        raise HTTPException(status_code=401, detail="Unauthorized")
    if file.content_type not in {"image/jpeg", "image/png", "application/octet-stream"}:
        raise HTTPException(status_code=415, detail="Unsupported image type")
    data = await file.read(MAX_IMAGE_BYTES + 1)
    await file.close()
    if not data or len(data) > MAX_IMAGE_BYTES:
        raise HTTPException(status_code=413, detail="Image must be at most 5 MB")
    decoded = cv2.imdecode(np.frombuffer(data, dtype=np.uint8), cv2.IMREAD_COLOR)
    del data
    if decoded is None:
        raise HTTPException(status_code=400, detail="Invalid image")
    try:
        vectors = engine.embed_faces(decoded) if engine else []
    except ValueError as error:
        raise HTTPException(status_code=422, detail=str(error)) from None
    finally:
        del decoded
    return EmbeddingResult(embeddings=vectors)
