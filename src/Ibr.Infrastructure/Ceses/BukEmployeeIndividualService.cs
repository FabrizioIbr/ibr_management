using Ibr.Application.Buk;
using Ibr.Application.Ceses;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Ceses;

internal sealed class BukEmployeeIndividualService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IBukSyncService bukSync) : IBukEmployeeIndividualService
{
    public Task<IReadOnlyList<BukEmpleadoLocalDto>> SearchLocalAsync(
        string term,
        CancellationToken cancellationToken = default) =>
        SearchLocalAsync(term, null, null, cancellationToken);

    public async Task<IReadOnlyList<BukEmpleadoLocalDto>> SearchLocalAsync(
        string? term,
        string? documentType,
        string? documentNumber,
        CancellationToken cancellationToken = default)
    {
        var normalizedTerm = term?.Trim();
        var normalizedDocument = documentNumber?.Trim();
        var normalizedType = documentType?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedTerm) && string.IsNullOrWhiteSpace(normalizedDocument))
        {
            return [];
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Employees.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(normalizedDocument))
        {
            query = query.Where(employee => employee.DocumentNumber == normalizedDocument);
            if (!string.IsNullOrWhiteSpace(normalizedType))
            {
                query = query.Where(employee => employee.DocumentType == normalizedType);
            }
        }
        else
        {
            query = query.Where(employee => employee.FullName.Contains(normalizedTerm!)
                                            || (employee.DocumentNumber != null && employee.DocumentNumber.Contains(normalizedTerm!)));
        }

        var items = await query
            .OrderBy(employee => employee.FullName)
            .Take(50)
            .Select(employee => new
            {
                employee.EmployeeId,
                employee.DocumentType,
                employee.DocumentNumber,
                employee.FullName,
                employee.Status,
                employee.HireDate,
                employee.FechaCese,
                employee.CompanyId,
                CompanyName = employee.Company != null ? employee.Company.Name : null,
                Cargo = employee.Cargo != null ? employee.Cargo.Name : null,
                Expedientes = db.CesadoProcesos.Count(cesado => cesado.EmployeeID == employee.EmployeeId)
            })
            .ToListAsync(cancellationToken);

        return items.Select(item => new BukEmpleadoLocalDto
        {
            EmployeeID = item.EmployeeId,
            TipoDocumento = item.DocumentType,
            Documento = item.DocumentNumber,
            Nombre = item.FullName,
            Cargo = item.Cargo,
            CompanyName = item.CompanyName,
            Status = item.Status,
            HireDate = item.HireDate,
            FechaCese = item.FechaCese,
            CompanyID = item.CompanyId,
            Expedientes = item.Expedientes
        }).ToList();
    }

    public async Task<IReadOnlyList<BukConnectionDto>> ListBukConnectionsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.IntegrationConnections.AsNoTracking()
            .Where(connection => connection.Provider == IntegrationProvider.Buk && connection.IsEnabled)
            .OrderBy(connection => connection.ConnectionName)
            .Select(connection => new BukConnectionDto
            {
                ConnectionId = connection.ConnectionId,
                ConnectionName = connection.ConnectionName
            })
            .ToListAsync(cancellationToken);
    }

    public Task<IReadOnlyList<BukVinculoDto>> FindLinksAsync(
        int connectionId,
        string documentNumber,
        CancellationToken cancellationToken = default) =>
        bukSync.FindLinksByDocumentAsync(connectionId, documentNumber, cancellationToken);

    public Task<IReadOnlyList<BukVinculoDto>> FindLinksAsync(
        int connectionId,
        string documentType,
        string documentNumber,
        CancellationToken cancellationToken = default) =>
        bukSync.FindLinksByDocumentAsync(connectionId, documentType, documentNumber, cancellationToken);

    public Task<BukRefrescoResultDto> RefreshAsync(
        int connectionId,
        int employeeId,
        CancellationToken cancellationToken = default) =>
        bukSync.RefreshEmployeeAsync(connectionId, employeeId, cancellationToken);
}
