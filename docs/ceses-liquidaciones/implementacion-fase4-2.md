# Implementación Fase 4.2 — Registrar cese

Fecha: 2026-11-30
Alcance: asistente de cuatro pasos para registrar un expediente desde un vínculo BUK cesado.

> No se recreó el portal ni la sección, no se insertaron registros en `Portals`/`PortalSections`, no se crearon tablas, no se ejecutaron migraciones, no se escribió en BUK/Zoho, no se enviaron correos, no se activaron cron jobs y no se hizo commit ni despliegue.

## 1. Ruta implementada

`/ceses/registrar` — sección existente del menú dinámico. No se modificaron rutas ni navegación.

## 2. Archivos creados

- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/RegistrarCese.razor`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/RegistrarCese.razor.css`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesStepper.razor`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesStepper.razor.css`

## 3. Archivos modificados

- `src/Ibr.Application/Ceses/CesesDtos.cs`
  - `BukEmpleadoLocalDto`: tipo de documento, empresa y cargo.
  - `BukVinculoDto`: tipo de documento y nombre de empresa.
  - `BukConnectionDto`, `CesadoDuplicadoDto` y `CrearCesadoDesdeBukRequest`.
- `src/Ibr.Application/Ceses/ICesesServices.cs`
  - `ICesadoService.CheckDuplicateAsync`.
  - `ICesadoService.CreateFromBukAsync`.
  - `IBukEmployeeIndividualService.SearchLocalAsync` por tipo/número, `ListBukConnectionsAsync` y `FindLinksAsync` con tipo.
- `src/Ibr.Application/Buk/IBukSyncService.cs`: búsqueda de vínculos con tipo de documento.
- `src/Ibr.Infrastructure/Ceses/BukEmployeeIndividualService.cs`: búsqueda local por nombre o tipo/número, conexiones habilitadas y búsqueda BUK con tipo.
- `src/Ibr.Infrastructure/Buk/BukSyncService.cs`: validación de tipo cuando BUK lo informa y nombre de empresa.
- `src/Ibr.Infrastructure/Ceses/CesadoService.cs`
  - Duplicidad exacta por empleado/fechas/empresa, incluso sin `ExpedienteClave`.
  - `CheckDuplicateAsync` con coincidencia exacta y potencial por superposición.
  - `CreateFromBukAsync` como flujo de escritura acotado.
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/Expedientes.razor`: botón “Registrar cese” habilitado hacia `/ceses/registrar`.
- `tests/Ibr.Tests/CesesFase3Tests.cs` y `tests/Ibr.Tests/CesesUiTests.cs`: pruebas nuevas.

## 4. Servicios reutilizados (firmas reales)

- `IBukEmployeeIndividualService.SearchLocalAsync(string? term, string? documentType, string? documentNumber, CancellationToken)`
- `IBukEmployeeIndividualService.ListBukConnectionsAsync(CancellationToken)`
- `IBukEmployeeIndividualService.FindLinksAsync(int connectionId, string documentType, string documentNumber, CancellationToken)`
- `IBukEmployeeIndividualService.RefreshAsync(int connectionId, int employeeId, CancellationToken)`
- `IBukSyncService.FindLinksByDocumentAsync(int connectionId, string? documentType, string documentNumber, CancellationToken)`
- `ICesadoService.CheckDuplicateAsync(int employeeId, DateOnly fechaIngreso, DateOnly fechaCese, int? companyId, CancellationToken)`
- `ICesadoService.CreateFromBukAsync(CrearCesadoDesdeBukRequest request, CancellationToken)`
- `ICesadoService.CreateAsync(CrearCesadoRequest request, CancellationToken)` — creación local existente.
- `BukApiClient.GetEmployeesByDocumentAsync` — consulta remota de solo lectura.

No se creó un segundo servicio de registro: `CreateFromBukAsync` es una ampliación acotada de `ICesadoService`.

## 5. Paso 1 — Colaborador

### Búsqueda local

- Por nombre completo.
- Por número de documento.
- Por tipo y número.
- Resultados compactos con nombre, documento, empresa, cargo, situación local, ingreso y cese.
- La búsqueda local es de solo lectura.

### Consulta BUK

- Formulario exclusivo con **tipo de documento** y **número de documento**.
- No se solicita `EmployeeID` al usuario.
- Catálogo inicial: `dni`, `carnet_ext`, `pasaporte`, `ruc`, `otro`; DNI como opción inicial.
- Validación por tipo: DNI 8 dígitos; carné 9–12 alfanumérico; pasaporte 6–20; RUC 11 dígitos; otros hasta 20. Se preservan ceros iniciales.
- La API de BUK se consulta por número; cuando BUK informa tipo, se exige coincidencia exacta. Si BUK no informa tipo, el vínculo se muestra y se conserva la advertencia visual.
- No se importa ni actualiza nada durante la búsqueda.
- No se ejecutan sincronizaciones generales.

## 6. Conexiones BUK

- Se listan únicamente conexiones `Provider = Buk` con `IsEnabled = true`.
- Una conexión: selección automática.
- Varias: selector por nombre descriptivo; no se elige la primera.
- Ninguna: mensaje de configuración pendiente.
- El `connectionId` no se escribe como constante. `BukPeru`/`1` es solo la configuración existente.
- Los vínculos se filtran a la empresa IBR (`CompanyID = 2`); el refresh también rechaza empresas distintas.
- La conexión se revalida en `CreateFromBukAsync`.

## 7. Paso 2 — Vínculo laboral

- Se listan todos los vínculos IBR devueltos por BUK.
- Se diferencia activo, cesado, información insuficiente y expediente previo.
- El vínculo activo no es seleccionable y muestra el mensaje de desvinculación pendiente.
- Múltiples vínculos: el usuario debe seleccionar uno; no se autoselecciona el más reciente.
- Reingreso: se puede elegir un vínculo histórico cesado aunque el colaborador tenga uno actual activo.
- Vínculos sin fechas completas no son seleccionables.
- Se comprueba duplicidad exacta y potencial por vínculo.
- Coincidencia exacta: enlace al expediente y bloqueo de creación.
- Coincidencia potencial por superposición: advertencia y bloqueo hasta revisión.
- La comprobación definitiva se repite en el backend durante la creación.

## 8. Paso 3 — Información administrativa

- Datos laborales de solo lectura desde el vínculo seleccionado.
- Periodo editable, con propuesta del mes de cese; máximo 20 caracteres.
- Liquidación: `Pendiente de evaluación` (`null`), `Sí` (`true`) o `No` (`false`). No se convierte `null` en `false`.
- Declaración inicial de activos: selección explícita **Sí** o **No**.
- No se ofrece “Pendiente de determinar” porque `TieneActivoEmpresa` es `BIT NOT NULL`; no se modificó el esquema.
- `EstadoVerificacionActivos` permanece `Sin verificar`; `TieneActivoVerificado` permanece `null`.
- Comentarios opcionales, máximo 1000 caracteres.
- Seguimiento activo inicial.
- No se solicitan NetoLbs, descuento, fechas de finanzas/liberación, macros, pago ni envío por plataforma.
- No hay escrituras en este paso.

## 9. Paso 4 — Confirmación y persistencia

La confirmación muestra tres bloques: colaborador, relación laboral e información administrativa. El mensaje aclara que los activos se verificarán después y que no existe liberación confirmada.

La persistencia ocurre **solo** al presionar “Crear expediente”. El flujo backend `CreateFromBukAsync`:

1. Valida guard de suplantación.
2. Valida conexión, empresa IBR, documento, fechas, periodo y comentarios.
3. Revalida el vínculo en BUK por tipo/número.
4. Exige coincidencia exacta de `EmployeeID`, empresa, ingreso, cese, cesado y no activo.
5. Rechaza vínculo activo o ambiguo.
6. Comprueba duplicidad exacta y potencial, incluso históricos sin `ExpedienteClave`.
7. Refresca el empleado individualmente y valida que BUK siga cesado y con la misma fecha.
8. Llama a `CreateAsync`, que vuelve a validar guard y duplicidad.
9. Genera `ExpedienteClave`, guarda la fotografía y registra la auditoría de creación.
10. Devuelve el expediente creado; la UI navega al detalle.

No se abre una transacción SQL mientras se esperan respuestas HTTP de BUK. Primero se valida BUK y luego se ejecutan las escrituras locales.

## 10. Concurrencia y errores

- Botón “Crear expediente” deshabilitado durante el procesamiento.
- Doble envío bloqueado con `processing`.
- Conflicto de unicidad: se informa y se ofrece el expediente existente.
- Error BUK: no se crea el expediente, no se confirma éxito y se permite reintentar.
- Error SQL: se muestra error, no se muestra éxito y se vuelve a consultar duplicidad para detectar una posible persistencia previa.
- Si la revalidación BUK devuelve un estado activo, una fecha distinta o una empresa distinta, se bloquea la creación.
- La creación local conserva el comportamiento existente de `CreateAsync` y su índice único.

## 11. Seguridad

- Página protegida con `PortalPolicies.RemuneracionesWrite`.
- Guard de suplantación validado en la UI y en `CreateFromBukAsync`.
- Filtro de empresa IBR en vínculos y creación.
- Validación de `connectionId` en backend.
- Validación de datos recibidos: documento, fechas, periodo, comentarios y liquidación.
- No se registran respuestas sensibles de BUK ni tokens.
- No se confía solo en la validación visual.

## 12. Pruebas

- **579 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nuevas pruebas:
  - `Busqueda_local_por_nombre_y_documento_respeta_tipo`
  - `Lista_solo_conexiones_buk_habilitadas`
  - `Duplicado_historico_sin_clave_se_detecta_por_fechas_y_empresa`
  - `Creacion_desde_buk_revalida_actualiza_y_audita`
  - `Documentos_validan_formato_sin_perder_ceros`
- Cobertura adicional existente: vínculo activo, duplicado, liquidación nullable, activos no verificados, auditoría, autorización y creación concurrente por unicidad.
- Las pruebas de escritura usan SQLite en memoria y datos simulados; no se crearon expedientes reales.

## 13. Compilación

- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias; compilada a directorio temporal por el proceso en ejecución.
- `Ibr.Tests`: correcta.

## 14. Limitaciones

- `TieneActivoEmpresa` es `BIT NOT NULL`: no existe “Pendiente de determinar” sin cambiar el esquema. Se exige Sí/No y la verificación queda pendiente.
- `RefreshEmployeeAsync` actualiza el empleado local antes de `CreateAsync`; si la creación falla después, el empleado puede quedar actualizado sin expediente. No hay transacción distribuida entre BUK y SQL Server.
- `CreateAsync` mantiene su secuencia de guardado existente (expediente y evento de auditoría en llamadas separadas); no se refactorizó para evitar ampliar el alcance.
- Si BUK asignara el mismo `EmployeeID` a un vínculo histórico y a uno actual, el refresh individual podría actualizar el registro actual. Se mitiga revalidando estado/fecha/empresa y bloqueando la creación si no coinciden, pero no se modifica el contrato de BUK.
- Las conexiones BUK no tienen una FK de empresa; se listan las habilitadas y la empresa se valida en el vínculo y en el refresh.
- No se implementó verificación Zoho automática; queda para Fase 4.3.
- No se implementaron las demás secciones del portal.

## 15. Preparación para Fase 4.3

El expediente creado queda con:

- `EstadoVerificacionActivos = Sin verificar`.
- `TieneActivoVerificado = null`.
- Declaración inicial `TieneActivoEmpresa` registrada.
- Fotografía laboral y `ExpedienteClave`.
- Evento de auditoría de creación.

La siguiente fase puede agregar la acción explícita “Verificar activos” y la pestaña de activos tecnológicos sin cambiar el flujo de registro.
