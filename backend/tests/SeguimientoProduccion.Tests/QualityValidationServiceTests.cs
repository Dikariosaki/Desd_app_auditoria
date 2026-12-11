using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Tests;

public sealed class QualityValidationServiceTests
{
    private readonly QualityValidationService service = new();

    [Theory]
    [InlineData(" PDF ", "scan.tif", false)]
    [InlineData(null, "scan.PDF", false)]
    [InlineData("TIFF", "scan.pdf", true)]
    [InlineData(null, "scan.tif", true)]
    [InlineData("JPEG", "scan.pdf", true)]
    public void ValidateFile_OnlyPdfIsAccepted(string? format, string fileName, bool invalid)
    {
        var result = service.ValidateFile(new AuditResultFile { Id = 3, FileFormat = format, FileName = fileName }, null);
        Assert.Equal(invalid, result.HasInvalidFormat);
        Assert.Equal(invalid ? QualityValidationService.InvalidFormatCode : null, result.BlockingCode);
    }

    [Fact]
    public void ValidateFile_LowDpiBlocksUnlessOverrideIsComplete()
    {
        var file = new AuditResultFile { Id = 9, FileName = "doc.pdf", FileFormat = "PDF", DpiX = 199, DpiY = 300 };
        var blocked = service.ValidateFile(file, 200);
        Assert.True(blocked.HasLowDpi);
        Assert.Equal(QualityValidationService.LowDpiCode, blocked.BlockingCode);

        file.DpiApprovedByUserId = 12;
        file.DpiApprovedAtUtc = DateTimeOffset.UtcNow;
        file.DpiApprovalReason = "Excepción aprobada";
        var approved = service.ValidateFile(file, 200);
        Assert.True(approved.HasApprovedDpiOverride);
        Assert.Null(approved.BlockingCode);
    }

    [Fact]
    public void ValidateFile_UnknownDpiWarnsWithoutBlocking()
    {
        var result = service.ValidateFile(new AuditResultFile { FileName = "doc.pdf", DpiX = null, DpiY = 300 }, 200);
        Assert.True(result.HasUnknownDpi);
        Assert.Null(result.BlockingCode);
    }
}
