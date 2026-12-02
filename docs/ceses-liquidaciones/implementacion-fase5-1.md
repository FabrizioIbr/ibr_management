# Implementación Fase 5.1 — Arquitectura del Portal Externo de Ceses

Fecha: 2026-11-30
Alcance: primera arquitectura de portales externos y diseño del seguimiento público de ceses.

> No se modificaron `Portals`/`PortalSections`, no se crearon tablas, no se ejecutaron migraciones, no se creó autenticación externa productiva, no se generaron enlaces ni OTP, no se expusieron expedientes reales, no se escribió en BUK/Zoho, no se enviaron correos, no se activó cron y no se hizo commit ni despliegue.

## 1. Decisión arquitectónica

Se adopta un **área pública aislada dentro del mismo host web**, bajo el prefijo `/externo/ceses`.

Motivos:

- Reutiliza la infraestructura y los servicios existentes sin duplicar base de datos ni motores.
- No altera la autenticación corporativa ni el `FallbackPolicy`.
- Permite publicar páginas anónimas explícitas sin abrir endpoints internos.
- Mantiene separación estricta de layout, navegación, autorización y datos.
- Deja preparado el camino para un dominio/subdominio público independiente.

No se creó un microservicio ni un segundo host en esta fase.

Condición de producción: si se requiere aislamiento de red, WAF o dominio público separado, el despliegue podrá mover este mismo conjunto de rutas a un host externo sin reutilizar cookies ni layouts corporativos.

## 2. Rutas públicas

- `/externo/ceses` — entrada pública.
- `/externo/ceses/acceso` — acceso individual (diseño).
- `/externo/ceses/verificacion` — verificación de identidad (diseño).
- `/externo/ceses/seguimiento` — seguimiento protegido (sin datos hasta Fase 5.2).
- Rutas de error:
  - `/externo/ceses/acceso-invalido`
  - `/externo/ceses/acceso-vencido`
  - `/externo/ceses/acceso-revocado`
  - `/externo/ceses/no-autorizado`
  - `/externo/ceses/verificacion-requerida`
  - `/externo/ceses/informacion-no-disponible`
  - `/externo/ceses/no-encontrado`
  - `/externo/ceses/error`
  - `/externo/ceses/sesion-finalizada`
  - catch-all `/externo/ceses/{*rest}`

No se usan rutas internas, IDs consecutivos, DNI ni EmployeeID como acceso público.

## 3. Layout externo

`ExternalPortalLayout`:

- Identidad institucional iBr.
- Encabezado público.
- Contenido.
- Pie institucional.
- Sin menú lateral, selector de portales, perfil corporativo, impersonación, enlaces a iBr Management ni login corporativo.

Es reutilizable por futuros portales externos.

## 4. Aislamiento de autenticación

- Las páginas externas llevan `[AllowAnonymous]` explícito.
- No usan Microsoft Entra ID.
- No heredan `PortalLayout`.
- No usan políticas internas.
- No comparten cookies ni claims corporativos.
- Un acceso externo no otorga permisos internos.
- `/ceses/expedientes` conserva su protección; la prueba de integración confirma que sigue exigiendo autenticación.

No se implementó todavía una cookie/sesión externa productiva. La Fase 5.2 deberá crear el esquema y las políticas externas.

## 5. Componentes creados

- `ExternalPortalLayout.razor` y CSS.
- `ExternoEntrada.razor` y CSS.
- `ExternoAcceso.razor` y CSS.
- `ExternoVerificacion.razor` y CSS.
- `ExternoSeguimiento.razor` y CSS.
- `ExternoError.razor` y CSS.
- `SeguimientoCeseView.razor` y CSS.
- `CeseSeguimientoPublicoDto`.
- `CeseSeguimientoPublicoCatalogo`.
- `CeseSeguimientoPublicoMapper`.

## 6. Contrato público

`CeseSeguimientoPublicoDto` se construye con campos explícitos:

- Nombre del extrabajador.
- Empresa.
- Fecha de cese.
- Última actualización.
- Estado actual público.
- Etapas públicas.
- Solicitudes públicas (referencia, tipo, estado, actualización, etapas).
- Equipos (tipo, estado, fecha de devolución).
- Liquidación pública:
  - Corresponde o no.
  - Estado de liberación administrativa.
  - Fecha de liberación.
  - Estado de pago.
  - Fecha de pago.
  - Última actualización.

No incluye:

- EmployeeID, CompanyID, VinculoLaboralId.
- Documento.
- ExpedienteClave, RowVersion.
- IDs de Zoho, TrasladoID, CesadoProcesoID.
- Importes netos, descuentos o comentarios internos.
- Observaciones internas, discrepancias o auditoría.
- Tokens, hashes, conexiones o credenciales.
- Números de serie completos.
- JSON o respuestas crudas de BUK/Zoho.

No se expone un endpoint público real. El mapper existe para la Fase 5.2.

## 7. Mensajes públicos

El catálogo público:

- Traduce estados operativos a mensajes para el extrabajador.
- Reutiliza `SolicitudEstadoCatalogo.MensajePublico`.
- No expone estados internos desconocidos como mensajes técnicos.
- Usa mensajes neutrales ante estados no reconocidos.
- Distingue verificación, activos pendientes, devolución en proceso, sin activos confirmados, liberación registrada y revisión.

`CARGO REGISTRADO` se presenta como finalización de la solicitud, no como liberación total del expediente.

## 8. Diseño del seguimiento

`SeguimientoCeseView` implementa los cinco bloques:

1. Bienvenida, empresa, cese y última actualización.
2. Estado actual de devolución.
3. Timeline por solicitud, con etapas respaldadas por eventos públicos.
4. Equipos, sin seriales ni IDs internos.
5. Liquidación pública, sin importes ni promesas de pago.

La página `/externo/ceses/seguimiento` permanece sin datos hasta disponer de una sesión externa válida.

## 9. Errores públicos

Todos los errores se resuelven dentro del layout externo:

- Acceso inválido, vencido o revocado.
- No autorizado.
- Verificación requerida.
- Información no disponible.
- Página no encontrada.
- Error inesperado.
- Sesión finalizada.

Ninguno redirige a Entra, login corporativo, dashboard interno, menú interno ni portal de Remuneraciones. No se aceptan `returnUrl` hacia destinos internos.

## 10. Infraestructura reutilizada

`PortalExternoAcceso` y `PortalExternoConsultaLog` ya existen y se conservan:

- Token hash, código hash/salt, vigencia, estado, intentos, verificación, consumo, revocación, responsable y motivo.
- Consulta asociada a acceso/expediente, fecha, ruta, resultado, IP, user-agent e intentos disponibles.

No se crearon tablas equivalentes ni se almacenaron tokens/OTP en texto plano. La lógica de emisión, consumo y consulta se implementará en Fase 5.2.

## 11. Pruebas

- **596 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nuevas pruebas de aislamiento:
  - Rutas públicas responden 200 sin challenge de Entra.
  - No contienen login de Microsoft, menú corporativo ni enlaces internos.
  - `/ceses/expedientes` sigue exigiendo autenticación.
- Nuevas pruebas de contrato público:
  - No expone campos internos, IDs, seriales ni importes.
  - Traduce estados.
  - Estados desconocidos tienen mensaje neutral.
- No se consultaron datos reales ni se modificaron expedientes.

## 12. Compilación

- `Ibr.Application`: correcta, 0 errores, 0 advertencias.
- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias (salida temporal por proceso en ejecución).
- `Ibr.Tests`: correcta.

## 13. Limitaciones

- No existe todavía sesión externa productiva ni cookie externa.
- No se generan ni validan enlaces/OTP.
- No hay endpoint público que devuelva expedientes reales.
- `/externo/ceses/seguimiento` no muestra datos.
- No se configuraron dominio, DNS, WAF ni despliegue externo.
- No se realizó revisión visual en navegador; solo pruebas de render HTML y revisión de código.
- La migración 76 de `FechaEnvioMacrosFinanzas` sigue pendiente; no se consultó esa columna en el portal externo.

## 14. Preparación para Fase 5.2

1. Implementar `PortalExternoAcceso` y `PortalExternoConsultaLog` con emisión de enlace y OTP.
2. Crear esquema/cookie externa independiente y políticas externas.
3. Implementar acceso por token hash, vigencia, intentos, consumo y revocación.
4. Crear endpoint público protegido que use `CeseSeguimientoPublicoDto` y el mapper.
5. Integrar `/externo/ceses/seguimiento` con la sesión externa validada.
6. Implementar bitácora de consultas sin tokens/OTP/respuestas sensibles.
7. Validar la matriz real de Zoho con documentos autorizados.
8. Revisar en navegador la experiencia mobile-first.
9. Definir dominio/subdominio público y despliegue aislado.
