namespace Ibr.Infrastructure.Portals;

/// <summary>
/// Claves y vigencia de la caché de portales. Los menús cambian poco, así que se guardan cinco
/// minutos por usuario. Al guardar/eliminar un maestro se incrementa la versión y todas las
/// entradas anteriores dejan de encontrarse, sin recorrer la caché clave por clave.
/// </summary>
internal static class PortalCache
{
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(5);

    private static long version;

    public static long Version => Interlocked.Read(ref version);

    public static void Invalidate() => Interlocked.Increment(ref version);

    public static object UserKey(int userId) => $"portals:user:{Version}:{userId}";
}
