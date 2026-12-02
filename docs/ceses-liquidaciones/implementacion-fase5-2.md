# Implementación Fase 5.2 — Portal externo funcional de Ceses

Fecha: 2026-11-30
Alcance: flujo completo de acceso externo, OTP, sesión aislada, seguimiento autorizado y gestión desde Remuneraciones.

> No se modificaron `Portals`/`PortalSections`, no se crearon tablas, no se ejecutaron migraciones, no se enviaron correos reales, no se usaron expedientes reales y no se hizo commit ni despliegue.

## 1. Infraestructura reutilizada

- `PortalExternoAcceso` y `PortalExternoConsultaLog`.
- `GraphMailService` / `IMailService`.
- `ICesadoService`, `ILiberacionService`, servicios de activos.
- `CeseSeguimientoPublicoDto`, mapper y catálogo público.
- `ExternalPortalLayout`, rutas y páginas de Fase 5.1.
- `CesadoProcesoHistorial` para auditoría de gestión interna.

No se crearon tablas equivalentes ni otro motor de expedientes.

## 2. Gestión desde Remuneraciones

Se agregó la pestaña **Acceso externo** en `/ceses/expedientes/{id}`:

- Estado, correo enmascarado, generación, vigencia, último acceso, consultas y revocación.
- Generar enlace individual.
- Enviar invitación al correo personal autorizado.
- Regenerar: invalida el acceso anterior.
- Revocar con motivo.
- Auditoría interna de generación/revocación en el historial del expediente.
- Solo `RemuneracionesWrite`; no se creó una sección de menú.

El correo completo se guarda únicamente como contacto autorizado (`CorreoDestino`); el token y el OTP no se almacenan en texto plano.

## 3. Enlaces individuales

- Token criptográfico de 256 bits (32 bytes).
- Base64 URL-safe.
- Persistencia exclusiva del hash SHA-256.
- Vigencia configurable (7 días por defecto).
- Asociación a `CesadoProcesoID` y empresa IBR.
- Revocación de accesos anteriores al generar uno nuevo.
- URL basada en `PublicBaseUrl`, no en el Host recibido.
- El token original solo se devuelve al generar; no se recupera desde el hash.
- El enlace generado se muestra una sola vez en la pantalla interna.
- Reenviar una invitación genera un enlace nuevo.

## 4. Flujo OTP

1. El extrabajador abre el enlace.
2. La página valida el token y muestra el correo enmascarado.
3. El usuario pulsa explícitamente “Enviar código”.
4. El servidor genera un código de 6 dígitos y lo envía con Graph.
5. El usuario introduce el código.
6. El servidor valida vigencia, uso único e intentos.
7. Se crea una sesión externa independiente.
8. Se abre el seguimiento.

Valores:

- Vigencia OTP: 5 minutos.
- Máximo de intentos: 5.
- Reenvío mínimo: 60 segundos.
- Código almacenado con PBKDF2-SHA256 + salt, no en texto plano.
- Código anterior invalidado al emitir uno nuevo.
- Errores genéricos, sin revelar si un expediente existe.

## 5. Sesión externa

- Esquema `ExternalCeses`, cookie independiente.
- Cookie `HttpOnly`, `SameSite=Lax`, `Secure` en producción, path `/externo/ceses`.
- Duración inicial 30 minutos, configurable.
- Sin claims ni roles corporativos.
- Claims: acceso externo, portal y expediente autorizado.
- Selector dinámico de autenticación: `/externo/ceses` usa el esquema externo; el resto conserva la cookie corporativa.
- La cookie corporativa no autoriza el portal externo y la externa no autoriza rutas internas.
- La sesión se revalida contra el acceso y el expediente en cada carga/consulta del servicio.
- Regenerar o revocar invalida el acceso; el servicio deja de devolver datos.

## 6. Seguimiento autorizado

`/externo/ceses/seguimiento` obtiene el expediente exclusivamente desde el `AccesoID` de la sesión. No acepta un ID de expediente del cliente.

Contrato público definitivo: nombre, empresa, fecha de cese, última actualización, estado actual, etapas, solicitudes, equipos y liquidación pública.

No expone:

- Documento, EmployeeID, CompanyID, vínculo, clave o RowVersion.
- IDs de Zoho/Traslado/Cesado.
- Seriales completos.
- Neto LBS, descuentos, comentarios o fechas internas de Finanzas.
- Auditoría, discrepancias internas, observaciones de Zoho, tokens o credenciales.

La acción “Actualizar información” vuelve a consultar solo datos locales.

## 7. Bitácora externa

Se usa `PortalExternoConsultaLog` para:

- OTP solicitado.
- Verificación exitosa/fallida.
- Consulta autorizada/denegada.
- Acceso denegado o finalización de sesión.

No se almacenan tokens, OTP, cookies, respuestas completas ni información personal innecesaria.

La auditoría interna del expediente registra solo generación/revocación de accesos, no cada consulta pública.

## 8. Seguridad adicional

- Rate limiting por IP en endpoints externos (30 solicitudes/minuto).
- `Cache-Control: no-store`, `Pragma: no-cache`.
- `Referrer-Policy: no-referrer` para evitar filtrar tokens en `Referer`.
- `X-Robots-Tag: noindex, nofollow`.
- Validación de token por hash.
- Comparación de OTP en tiempo constante.
- Intentos y reenvío limitados.
- Sin redirecciones a Entra ni al sistema interno.
- Sin redirecciones abiertas: destinos fijos del portal externo.
- Sin consultas BUK/Zoho desde el portal externo.
- Filtro IBR y expediente autorizado.

## 9. Pruebas

- **599 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nuevas pruebas:
  - Token inválido no revela información.
  - Flujo token → OTP → sesión → seguimiento → revocación.
  - Código reutilizado rechazado.
  - Límite de intentos.
  - Token vencido.
  - Rutas públicas sin challenge de Entra.
  - Rutas internas siguen protegidas.
  - Contrato público sin campos internos/importes/seriales.
- Escrituras y correos simulados en SQLite; no se enviaron OTP reales.

## 10. Compilación

- `Ibr.Application`: correcta, 0 errores, 0 advertencias.
- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias (salida temporal por proceso en ejecución).
- `Ibr.Tests`: correcta.

## 11. Dependencias de esquema

Pendientes de aprobación/ejecución:

- **76**: `CesadoProceso.FechaEnvioMacrosFinanzas`.
- **77**: `PortalExternoAcceso.CorreoDestino`, `CodigoExpiraEl`, `CodigoEnviadoEl`.

Orden obligatorio: aprobar scripts → aplicar 76 y 77 → verificar columnas → configurar `PublicBaseUrl` → desplegar el código.

Sin 77, el portal externo no puede enviar OTP ni persistir el correo autorizado. Sin 76, no deben ejecutarse consultas que usen la fecha de macros.

## 12. Limitaciones

- No se enviaron correos ni OTP reales; solo pruebas simuladas.
- No se configuró un dominio/subdominio ni `PublicBaseUrl` productivo.
- No se realizó revisión visual en navegador; se validó render HTML y compilación.
- No se validó la matriz real de Zoho en esta fase.
- No se implementó sincronización automática ni Configuración.
- La autorización de gestión de accesos se apoya en `RemuneracionesWrite`; las operaciones excepcionales siguen con `RemuneracionesAdmin`.
- El servicio externo es una excepción deliberada al guard de suplantación corporativo: no acepta sesiones internas y no modifica expedientes, solo accesos externos.

## 13. Cierre

El flujo queda funcional en entorno controlado: Remuneraciones genera un acceso, se envía una invitación/OTP simulado, el extrabajador valida el código, recibe una cookie externa y consulta el seguimiento público autorizado. La producción queda condicionada a los scripts 76/77, la configuración pública y la validación de correo real.
