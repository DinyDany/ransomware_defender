function Get-SilradReportModelName {
    param($Report)
    switch ($Report.model_id) {
        'extra_trees' { return 'SILRAD v2 · Extra Trees' }
        'hist_gradient' { return 'SILRAD v2 · HistGradientBoosting' }
        'random_forest' { return 'SILRAD v2 · Random Forest' }
        default { return $Report.primary_detection_model }
    }
}

function Format-HumanLocalDateTime {
    param($Value)

    if ($null -eq $Value) {
        return "unknown"
    }

    $format = "MM/dd/yyyy HH:mm:ss"
    $culture = [System.Globalization.CultureInfo]::InvariantCulture

    if ($Value -is [DateTimeOffset]) {
        return $Value.ToLocalTime().ToString($format, $culture)
    }

    if ($Value -is [DateTime]) {
        if ($Value.Kind -eq [DateTimeKind]::Utc) {
            return $Value.ToLocalTime().ToString($format, $culture)
        }

        return $Value.ToString($format, $culture)
    }

    $text = [string]$Value
    if ([string]::IsNullOrWhiteSpace($text)) {
        return "unknown"
    }

    $parsedHuman = [DateTime]::MinValue
    if ([DateTime]::TryParseExact(
            $text,
            $format,
            $culture,
            [System.Globalization.DateTimeStyles]::None,
            [ref]$parsedHuman)) {
        return $parsedHuman.ToString($format, $culture)
    }

    $parsedUtcText = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParseExact(
            $text,
            "yyyy-MM-dd HH:mm:ss 'UTC'",
            $culture,
            [System.Globalization.DateTimeStyles]::AssumeUniversal,
            [ref]$parsedUtcText)) {
        return $parsedUtcText.ToLocalTime().ToString($format, $culture)
    }

    $parsedOffset = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParse(
            $text,
            $culture,
            [System.Globalization.DateTimeStyles]::AssumeUniversal,
            [ref]$parsedOffset)) {
        return $parsedOffset.ToLocalTime().ToString($format, $culture)
    }

    $parsedDate = [DateTime]::MinValue
    if ([DateTime]::TryParse(
            $text,
            $culture,
            [System.Globalization.DateTimeStyles]::AssumeUniversal,
            [ref]$parsedDate)) {
        if ($parsedDate.Kind -eq [DateTimeKind]::Utc) {
            return $parsedDate.ToLocalTime().ToString($format, $culture)
        }

        return $parsedDate.ToString($format, $culture)
    }

    return $text
}

function Format-HumanDateTime {
    param($Value)

    return Format-HumanLocalDateTime $Value
}
