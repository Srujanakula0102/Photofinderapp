# Local face-search service (prototype)

The FastAPI service detects faces with OpenCV YuNet and generates normalized 512-value ArcFace embeddings using OpenVINO on CPU. It listens on loopback only. Guest image bytes are decoded in memory; request bodies and guest embeddings are not logged or written to disk. Only event-photo embeddings are saved by the API in PostgreSQL.

## Setup on Windows

1. Use Python 3.14 (the current local Python is 3.14.7). From the repository root:

   ```powershell
   py -3.14 -m venv ai/.venv
   ai/.venv/Scripts/python -m pip install -r ai/service/requirements.txt
   ai/.venv/Scripts/python ai/service/download_models.py
   ```

   The ArcFace model download is large (roughly 250 MB). Model files are ignored by Git.

2. Open `backend/api/appsettings.Development.example.json`, choose a long random `Ai:ApiKey`, and copy the file to `backend/api/appsettings.Development.json` if you have not already created that local file. Add the same value as `AI_API_KEY` in the AI terminal below. Keep this value private.

3. In a separate PowerShell terminal, from the repository root, set the key and start the service:

   ```powershell
   $env:AI_API_KEY = "paste-the-same-random-value-here"
   Set-Location ai/service
   ..\.venv\Scripts\python -m uvicorn main:app --host 127.0.0.1 --port 8001
   ```

4. Restart the backend after setting `Ai:BaseUrl` and the matching `Ai:ApiKey`. Sign in as Admin, open the organizer panel, and choose **Index event photos**. Then use **Find my photos** in the guest gallery.

## Prototype limits

- Search is event-scoped, limited to five requests per minute per IP, and requires a checked consent notice. Query images are limited to 5 MB and are not retained.
- The API stores embeddings in PostgreSQL `real[]` and compares them in memory. This is suitable only for small local galleries; larger events need a vector index such as pgvector.
- Results are ranked best-effort matches, not identity verification. Face angle, lighting, resolution, and image quality affect results. A published model benchmark does not guarantee performance for this event.
- Keep the AI service on a private network beside the API in production. Do not expose its port publicly. Review applicable privacy, consent, retention, and biometric-data requirements before production use.
