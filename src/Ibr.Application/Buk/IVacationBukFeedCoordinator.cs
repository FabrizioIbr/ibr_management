namespace Ibr.Application.Buk;

/// <summary>Serializa la lectura y persistencia del feed earned_vacations completo de un empleado.</summary>
public interface IVacationBukFeedCoordinator
{
    Task<IAsyncDisposable> EnterAsync(int employeeId, CancellationToken cancellationToken = default);
}
