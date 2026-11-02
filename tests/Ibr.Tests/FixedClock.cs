namespace Ibr.Tests;

/// <summary>
/// Reloj de prueba: fija el instante UTC para que el cálculo FIFO no dependa del día en que corren
/// las pruebas ni de la zona horaria de la máquina. <see cref="Advance"/> mueve el tiempo hacia adelante.
/// </summary>
internal sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
{
    private DateTimeOffset _utcNow = utcNow;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
}
