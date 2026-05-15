# Future Model Improvements

This project is a defensive, research-oriented prototype. The first SILRAD baseline uses Random Forest because it is simple, explainable, and works well with tabular features.

## Candidate Models

- XGBoost or LightGBM for stronger tabular performance and feature importance analysis.
- Isolation Forest for anomaly detection when labeled ransomware data is limited.
- Online learning models for drift-aware incremental updates.
- Calibrated classifiers for better probability thresholds.

## Dataset Expansion

- Combine SILRAD with other Sysmon-compatible datasets after normalizing column names.
- Keep family-level metadata where available so train/test splits can measure generalization across ransomware families.
- Maintain a strict separation between training and evaluation captures to avoid leakage.

## False Positive Reduction

- Add benign-heavy validation sets from real administrative tools and developer workflows.
- Track which Sysmon event types produce warnings.
- Tune warn/block thresholds against precision, recall, and analyst review cost.

## Detection Latency

- Measure how many seconds and how many Sysmon events are needed before a warning appears.
- Compare latency by ransomware family and by benign workload type.
- Record the first high-risk event timestamp in JSON logs for later reporting.

## C# ONNX Runtime Integration

- Export the Python model to ONNX once the feature schema is stable.
- Load `silrad_feature_columns.json` in the C# agent to preserve column order.
- Convert mapped Sysmon events into the numeric tensor expected by ONNX Runtime.
- Keep DryRun as the default while validating model quality.
