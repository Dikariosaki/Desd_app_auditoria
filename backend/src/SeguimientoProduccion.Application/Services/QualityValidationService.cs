using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed record QualityFileValidation(
    int FileId,
    string FileName,
    string? NormalizedFormat,
    double? DetectedDpiX,
    double? DetectedDpiY,
    int? RequiredMinDpi,
    bool HasInvalidFormat,
    bool HasLowDpi,
    bool HasUnknownDpi,
    bool HasApprovedDpiOverride,
    string? BlockingCode);

public sealed class QualityValidationService
{
    public const string InvalidFormatCode = "ONLY_PDF_ALLOWED";
    public const string LowDpiCode = "LOW_DPI";

    public QualityFileValidation ValidateFile(AuditResultFile file, int? requiredMinDpi)
    {
        var format = NormalizeFormat(file.FileFormat, file.FileName);
        var invalidFormat = format != "PDF";
        var lowDpi = requiredMinDpi is > 0 &&
            (file.DpiX is double x && x < requiredMinDpi || file.DpiY is double y && y < requiredMinDpi);
        var unknownDpi = requiredMinDpi is > 0 && (file.DpiX is null || file.DpiY is null);
        var overrideActive = file.DpiApprovedByUserId is not null && file.DpiApprovedAtUtc is not null
            && !string.IsNullOrWhiteSpace(file.DpiApprovalReason);

        return new QualityFileValidation(file.Id, file.FileName, format, file.DpiX, file.DpiY,
            requiredMinDpi, invalidFormat, lowDpi, unknownDpi, overrideActive,
            invalidFormat ? InvalidFormatCode : lowDpi && !overrideActive ? LowDpiCode : null);
    }

    private static string NormalizeFormat(string? fileFormat, string fileName)
    {
        var format = fileFormat?.Trim();
        if (string.IsNullOrEmpty(format))
            format = Path.GetExtension(fileName).TrimStart('.');
        return format.ToUpperInvariant();
    }
}
