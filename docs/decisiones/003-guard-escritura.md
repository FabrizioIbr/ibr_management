# Decisión: guard de escritura

`IImpersonationWriteGuard.EnsureCanWriteAsync` es obligatorio en todo servicio que escribe.
En API, además, un filtro global devuelve 403 a cualquier método no seguro bajo suplantación.
La UI oculta acciones, pero el servidor es la autoridad. Excepción: el ciclo de vida de
`Log_Impersonation` (inicio, renovación, cierre).
