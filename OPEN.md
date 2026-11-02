# Ibr.Management

## Stack
- .NET 10, Blazor Server + ASP.NET Core (controllers), EF Core 10, SQL Server
- Base local: `ibr_management` (database-first, ya existe)
- Pruebas: xUnit (SQLite en memoria)

## Arquitectura (dependencias hacia adentro)
- Ibr.Domain: entidades puras, sin paquetes de infraestructura
- Ibr.Application: contratos de casos de uso y DTOs
- Ibr.Infrastructure: DbContext, configuraciones EF, servicios y registro de DI
- Ibr.Api: controllers (biblioteca; la hospeda Ibr.Web, no se ejecuta sola)
- Ibr.Web: Blazor Server + Radzen, host de la app y de los controllers
- Prohibido: MediatR, AutoMapper. Mapeo manual con métodos de extensión.

## Reglas
- Nunca exponer entidades en la API; solo DTOs
- async/await con CancellationToken en todo acceso a datos
- Prohibido escribir secretos en el código o en appsettings*.json:
  la cadena de conexión va en User Secrets (clave `ConnectionStrings:Default`)
- Fechas de negocio = `DateOnly` en calendario de Perú, y "hoy" sale de un `TimeProvider` inyectado
  (zona `America/Lima`, o `SA Pacific Standard Time` si falla en Windows). Marcas de auditoría en UTC.
  Prohibido `DateTime.Now` / `DateTime.Today`: usa `clock.PeruToday()` o `clock.UtcStamp()` (`Ibr.Application.Time.PeruTime`)
- Borrado lógico: Users.DeletedAt NULL = activo
- Cambios pequeños, un commit por tarea, explicar qué hiciste al terminar
- No tocar la base de datos sin que yo lo pida