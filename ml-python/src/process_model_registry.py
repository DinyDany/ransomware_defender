"""Fixed v2 model names shared by the controller, trainer, replay and API."""
from pathlib import Path

DEFAULT_MODEL = "random_forest"
MODELS = {
    DEFAULT_MODEL: ("Random Forest", "RandomForestClassifier"),
    "extra_trees": ("Extra Trees", "ExtraTreesClassifier"),
    "hist_gradient": ("HistGradientBoosting", "HistGradientBoostingClassifier"),
}
MODEL_ENV = "RANSOMWARE_DEFENSE_PROCESS_MODEL"


def model_files(root, model_id):
    if model_id not in MODELS:
        raise ValueError("Ismeretlen SILRAD v2 modell.")
    directory = Path(root) / "ml-python/models"
    stem = "silrad_process_events" + ("" if model_id == DEFAULT_MODEL else "_" + model_id)
    return directory / (stem + ".joblib"), directory / (stem + "_metadata.json")


def model_options(root):
    return [{"id": key, "title": name, "available": all(p.is_file() for p in model_files(root, key))}
            for key, (name, _) in MODELS.items()]
