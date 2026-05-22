# SILRAD Model Training Workflow

This workflow trains the defensive research model from local SILRAD-compatible CSV files. It does not download malware samples and does not execute malware.

## Add a New SILRAD-Compatible CSV

1. Place the CSV in a local data directory, for example `data/silrad/new_capture.csv`.
2. Keep the SILRAD-style column names where possible.
3. Include a `class` column for supervised training and evaluation:
   - `0` = goodware
   - `1` = ransomware
4. Do not include real malware binaries or destructive scripts in the repository.

## Train

Default training uses:

```powershell
ml-python\.venv\Scripts\python.exe ml-python\src\train_model.py
```

To train from another local SILRAD-compatible file:

```powershell
ml-python\.venv\Scripts\python.exe ml-python\src\train_model.py --input data\silrad\new_capture.csv
```

Training writes:

- `ml-python\models\silrad_random_forest.joblib`
- `ml-python\models\silrad_preprocessor.joblib`
- `ml-python\models\silrad_feature_columns.json`
- `ml-python\models\model_metadata.json`

## Evaluate

Default evaluation uses `SILRAD-dataset-SILRAD-1.0\fasttext-testmodel.csv`:

```powershell
ml-python\.venv\Scripts\python.exe ml-python\src\evaluate_model.py
```

Evaluation reports accuracy, precision, recall, F1-score, confusion matrix, classification report, and ROC-AUC when available.

## Update the C# Agent Feature Columns

The C# agent reads the Python-generated feature list from:

```text
ml-python\models\silrad_feature_columns.json
```

Keep `ModelFeatureColumnsPath` in `agent-csharp\RansomwareDefense.Agent\appsettings.json` pointed at that file. After retraining, restart the DryRun agent so it reloads the feature column order.

## Predict a Local CSV

```powershell
ml-python\.venv\Scripts\python.exe ml-python\src\predict_silrad_csv.py --input data\silrad\new_capture.csv
```

The script prints the first 20 rows as:

```text
row_index,predicted_class,ransomware_probability,decision
```
