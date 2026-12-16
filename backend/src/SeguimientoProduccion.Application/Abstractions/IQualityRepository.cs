using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IQualityRepository
{
    Task<QualityWorkPage> GetQualityWorkAsync(QualityWorkQuery query, int userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<QualityBoxSummary>> GetQualityBoxesAsync(int userId, string? query, string state,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<QualityRecordValidation?> GetQualityValidationAsync(long recordKey, int? assignedUserId, CancellationToken cancellationToken);
    Task<string> RecordQualityOpenAsync(long recordKey, int userId, DateTimeOffset openedAt, CancellationToken cancellationToken);
    Task<string> RecordQualityBoxOpenAsync(string boxCode, int userId, DateTimeOffset openedAt, CancellationToken cancellationToken);
    Task<string> SaveQualityBoxReviewAsync(string boxCode, int userId, bool complete, DateTimeOffset now, CancellationToken cancellationToken);
    Task<string> SaveReviewAsync(long recordKey, int userId, bool complete, DateTimeOffset now, CancellationToken cancellationToken);
}
