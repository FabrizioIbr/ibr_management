# Convenciones

## Nombres e idioma
- Código, archivos, clases y carpetas estructurales en **inglés** (`Shell`, `Shared`, `Portals`, `Components`, `Services`).
- Textos de interfaz en **español**.
- Nombres de portal tal como los conoce el negocio (`ControlVacaciones`, `GestionMaestros`, `Remuneraciones`).
- Un concepto, un nombre. Evitar `Vacation*` y `Vacaciones*` para lo mismo en código nuevo.

## Componentes
- Máximo orientativo **300 líneas** por `.razor`.
- Código nuevo **sin lógica de negocio ni acceso a BD** dentro de `.razor`: la página orquesta, el servicio ejecuta.
- Componentes compartidos: comentario de cabecera con qué es y **quién lo usa**.
- Promoción a `Shared` solo cuando lo usan **2+ portales**. Lo de un portal vive en su carpeta.

## Servicios y datos
- Escrituras pasan por `EnsureCanWriteAsync`; el guard es obligatorio.
- Consultas con `AsNoTracking` cuando no se modifica.
- Fechas de negocio `DateOnly`; auditoría en UTC vía `TimeProvider`.

## SQL
- Scripts idempotentes y transaccionales en `db/migrations/`, prefijo numérico y fecha.
- Una columna creada y usada en el mismo script va con `EXEC` o tras `GO`.
- La app no migra sola: el script se ejecuta antes del build que lo necesita.

## Pruebas
- Un cambio de comportamiento = una prueba. Fechas fijas con `FixedClock`.
- La suite completa debe quedar verde antes de entregar.
