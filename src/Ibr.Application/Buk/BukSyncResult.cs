namespace Ibr.Application.Buk;

public sealed record BukSyncResult(
    int Areas,
    int Cargos,
    int CargoAreas,
    int EmployeesRead,
    int EmployeesSaved,
    int EmployeesDeactivated,
    int NewUsers,
    DateTimeOffset SyncedAt,
    int EmployeesMissingPending = 0,
    int PersonLinksReconciled = 0,
    int HireDateAnomalies = 0,
    bool MissingDeactivationSkipped = false,
    int BossUnresolved = 0,
    int ConfirmedCessations = 0,
    IReadOnlyList<string>? RequestedDocumentsNotFound = null);
