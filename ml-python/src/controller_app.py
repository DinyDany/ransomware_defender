"""Loopback-only HTTP controller, independent of the model inference service."""
from __future__ import annotations

from contextlib import asynccontextmanager
import json
from pathlib import Path
import secrets
from typing import Literal

from fastapi import BackgroundTasks, FastAPI, HTTPException, Query, Request
from fastapi.responses import FileResponse, JSONResponse
from pydantic import BaseModel, ConfigDict
from starlette.middleware.trustedhost import TrustedHostMiddleware

from controller_data import ResearchData
from controller_jobs import ACTIONS, JobManager
from controller_identity import APPLICATION, PROTOCOL, workspace_id
from controller_measurements import MeasurementRequest, catalog as measurement_catalog
from process_model_registry import model_files, MODELS, DEFAULT_MODEL

ROOT = Path(__file__).resolve().parents[2]
STATIC = Path(__file__).resolve().parent / "controller_static"


class ActionRequest(BaseModel):
    model_config = ConfigDict(extra="forbid")
    action: str
    source: str | None = None


class ServiceStart(BaseModel):
    model_config = ConfigDict(extra="forbid", strict=True)
    model_id: str | None = None
    enforce: bool = False
    confirm_enforcement: bool = False


def create_app(root=ROOT, manager=None, shutdown=None):
    data = ResearchData(root)
    jobs = manager or JobManager(root)
    token = secrets.token_urlsafe(32)

    @asynccontextmanager
    async def lifespan(app):
        yield
        jobs.close()

    app = FastAPI(title="Ransomware Defender vezérlő", docs_url=None, redoc_url=None, openapi_url=None, lifespan=lifespan)
    app.state.jobs, app.state.data = jobs, data
    app.add_middleware(TrustedHostMiddleware, allowed_hosts=["127.0.0.1", "localhost"], www_redirect=False)

    @app.middleware("http")
    async def local_boundary(request: Request, call_next):
        origin = request.headers.get("origin")
        expected = f"{request.url.scheme}://{request.headers.get('host', '')}"
        if request.headers.get("sec-fetch-site") == "cross-site" or (origin and origin != expected):
            return JSONResponse({"detail": "Csak a helyi vezérlőfelület kérései engedélyezettek."}, status_code=403)
        if request.method not in {"GET", "HEAD"}:
            if not origin or not secrets.compare_digest(request.headers.get("x-controller-token", ""), token):
                return JSONResponse({"detail": "Érvénytelen vezérlőmunkamenet. Frissítsd az oldalt."}, status_code=403)
            if int(request.headers.get("content-length", "0") or "0") > 4096:
                return JSONResponse({"detail": "Túl nagy kérés."}, status_code=413)
        response = await call_next(request)
        response.headers["Cache-Control"] = "no-store"
        response.headers["X-Content-Type-Options"] = "nosniff"
        response.headers["Referrer-Policy"] = "no-referrer"
        if "Content-Security-Policy" not in response.headers:
            response.headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'"
        return response

    @app.exception_handler(ValueError)
    async def invalid_action(request, exc):
        return JSONResponse({"detail": str(exc)}, status_code=409)

    @app.get("/")
    def index():
        return FileResponse(STATIC / "index.html")

    @app.get("/assets/{name}")
    def asset(name: Literal["app.js", "app.css"]):
        return FileResponse(STATIC / name)

    @app.get("/api/identity")
    def identity():
        return {"application": APPLICATION, "protocol": PROTOCOL, "workspace_id": workspace_id(data.root)}

    @app.get("/api/bootstrap")
    def bootstrap():
        return {"token": token, "actions": ACTIONS, "files": data.catalog(), "experiments": data.experiments(), "runs": data.runs(),
                "measurements": measurement_catalog(data.root)}

    @app.get("/api/catalog")
    def catalog():
        return {"files": data.catalog(refresh=True), "experiments": data.experiments(), "runs": data.runs()}

    @app.get("/api/state")
    def state():
        api = jobs.api_status()
        agent = jobs.agent_state()
        key = api.get("model_id")
        model_path = model_files(data.root, key if isinstance(key, str) and key in MODELS else DEFAULT_MODEL)[1]
        try:
            model = json.loads(model_path.read_text(encoding="utf-8"))
            active = {"representation": model.get("representation"), "feature_count": len(model.get("schema", {}).get("feature_columns", [])),
                "model_hash": model.get("model_sha256"), "exported_at": model.get("exported_at") or model.get("trained_at")}
        except (OSError, ValueError):
            active = {"representation": None, "feature_count": 0, "model_hash": None}
        api["restart_needed"] = bool(api.get("model_hash") and active.get("model_hash") and api["model_hash"] != active["model_hash"])
        return {"api": api, "agent": agent,
            "jobs": jobs.jobs(), "busy": jobs.busy(), "model": active,
            "sysmon": data.read_json(data.root / "logs/sysmon_readiness/sysmon_silrad_readiness_report.json")}

    @app.post("/api/actions", status_code=202)
    def action(request: ActionRequest):
        source = data.run_directory(request.source) if request.action in {"export_dashboard", "export_thesis"} else None
        return jobs.action(request.action, source)

    @app.get("/api/measurements/options")
    def measurement_options():
        return measurement_catalog(data.root)

    @app.get("/api/measurements/replay-groups")
    def replay_groups():
        from silrad_replay import replay_groups
        return replay_groups(data.root)

    @app.post("/api/measurements", status_code=202)
    def measurement_start(request: MeasurementRequest):
        source = data.run_directory(request.holdout_source) if request.holdout_source else None
        return jobs.start_measurement(request, source)

    @app.post("/api/services/{service}/start", status_code=202)
    def service_start(service: Literal["api", "agent"], request: ServiceStart | None = None):
        options = request or ServiceStart()
        if service == "api":
            if options.enforce or options.confirm_enforcement:
                raise ValueError("Folyamatleállítás csak az agent indításakor kérhető.")
            return jobs.start_api(options.model_id) if options.model_id is not None else jobs.start_api()
        if options.model_id is not None:
            raise ValueError("A modell az API indításakor választható ki.")
        return jobs.start_agent(enforce=options.enforce, confirm_enforcement=options.confirm_enforcement)

    @app.post("/api/services/{service}/stop")
    def service_stop(service: Literal["api", "agent"]):
        if service == "agent":
            return jobs.stop_agent()
        if service == "api" and any(r["action"] == "run_measurement" and not r["finished_at"] for r in jobs.records.values()):
            raise ValueError("Az API-t a futó mérés használja. Előbb állítsd le a mérést.")
        if service == "api" and (jobs.owned_service("agent") or any(
                r["action"] == "build_agent" and r["status"] in {"queued", "running", "stopping"} for r in jobs.jobs())):
            raise ValueError("Előbb állítsd le az agentet, illetve az indítását.")
        row = jobs.owned_service(service)
        if not row:
            raise ValueError("Ezt a szolgáltatást nem a vezérlő indította; innen nem állítható le.")
        return jobs.cancel(row["id"])

    @app.post("/api/jobs/{identifier}/cancel")
    def cancel(identifier: str):
        row = jobs.records.get(identifier)
        if row and row.get("service") == "api" and any(r["action"] == "run_measurement" and not r["finished_at"] for r in jobs.records.values()):
            raise ValueError("Az API-t a futó mérés használja. Előbb állítsd le a mérést.")
        if row and row.get("service") == "api" and (jobs.owned_service("agent") or any(
                r["action"] == "build_agent" and r["status"] in {"queued", "running", "stopping"} for r in jobs.jobs())):
            raise ValueError("Előbb állítsd le az agentet.")
        return jobs.cancel(identifier)

    @app.get("/api/jobs/{identifier}/log")
    def log(identifier: str):
        return {"text": jobs.log(identifier)}

    @app.get("/api/files/{file_id}/content")
    def content(file_id: str):
        path, item = data.file(file_id)
        with path.open("rb") as stream:
            text = stream.read(300_000).decode("utf-8-sig", errors="replace")
        return {"text": text, "truncated": item["size"] > 300_000, "file": item}

    @app.get("/api/files/{file_id}/download")
    def download(file_id: str):
        path, item = data.file(file_id)
        return FileResponse(path, filename=item["name"], media_type="application/octet-stream")

    @app.get("/api/files/{file_id}/preview")
    def preview(file_id: str):
        path, _ = data.file(file_id)
        if path.suffix.lower() != ".html":
            raise HTTPException(400, "Ez a fájl nem HTML-riport.")
        return FileResponse(path, media_type="text/html", headers={
            "Content-Security-Policy": "sandbox allow-scripts; default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; frame-ancestors 'self'"})

    @app.get("/api/tables/{file_id}")
    def table(file_id: str, offset: int = Query(0, ge=0), limit: int = Query(50, ge=1, le=100),
              label: str = "", event: str = "", outcome: str = "", search: str = Query("", max_length=150),
              partition: str = "", method: str = ""):
        return data.table(file_id, offset, limit, label, event, outcome, search, partition, method)

    @app.post("/api/shutdown")
    def stop_controller(background: BackgroundTasks):
        def finish():
            jobs.close()
            if shutdown:
                shutdown()
        background.add_task(finish)
        return {"stopping": True}

    return app
