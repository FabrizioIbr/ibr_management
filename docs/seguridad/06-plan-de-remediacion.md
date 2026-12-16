# 06 — Plan de remediación

**Naturaleza:** plan propuesto de remediación; **no implementado en esta fase**.  
**Prioridad:** primero hallazgos altos (H-01 a H-06), luego medios (H-07 a H-15) y finalmente bajos/informativos (H-16 a H-21).  
**Restricción:** coordinar cambios con el Objetivo de Gestión Vacacional; no mezclar refactors funcionales con cambios de seguridad sin control de regresión y autorización.  
**Esfuerzo:** S ≤ 1 día; M = 2–5 días; L > 5 días (orientativo, incluye diseño, implementación, pruebas y evidencia).

---

## 1. Fase 0 — Contención y cierre inmediato (0–15 días)

| Orden | Hallazgo | Acción propuesta | Esfuerzo | Responsable sugerido | Criterio de cierre / evidencia |
|---:|---|---|---:|---|---|
| 1 | H-01 | Restringir `ForwardedHeaders` a proxies conocidos/App Service; no aceptar `X-Forwarded-Host/Proto/For` arbitrarios desde Internet; fijar `PublicOrigin` en producción; evaluar restricción de acceso al hostname `*.azurewebsites.net` | S/M | Dev Backend + DevOps Azure | Configuración revisada + prueba local de intento con cabeceras falsas; IP de auditoría correcta |
| 2 | H-03 | Verificación de rol en servidor para servicios invocados por Blazor de Gestión Maestros: `MaestrosService.SaveAsync/DeleteAsync`, conexiones, portales/secciones, automatizaciones y ejecución manual de endpoints; usar `IAuthorizationService` con `IntegrationsAdmin`/`EffectiveStaff` | M | Dev Backend + Arquitecto | Pruebas de autorización por rol/portal y evidencia de denegación para usuario sin `System_Admin` |
| 3 | H-04 | Añadir validación obligatoria `CompanyID=2` antes de leer/mutar en Ceses y Movimientos de Vacaciones; corregir `CesesController.Update` para validar antes de guardar; filtrar `Diagnostico`; pruebas cross-company | M | Dev Backend + QA | Suite de pruebas de acceso cruzado entre empresas en verde; revisión de endpoints |
| 4 | H-06 | Activar Azure SQL Auditing con destino Log Analytics/Storage y retención; configurar diagnostic settings de App Service, SQL, Key Vault y Application Insights; activar Defender for App Service/SQL/Key Vault según política; definir alertas mínimas | M | DevOps Azure + Seguridad corporativa | Capturas/consultas read-only de `auditingSettings`, diagnostic settings y pricings; alerta de prueba en Log Analytics |
| 5 | H-07 | Acordar RPO/RTO y retención con negocio/DBA; ampliar PITR/LTR/geo-redundancia según criticidad; documentar y ejecutar prueba de restauración en entorno aislado | S/M | DBA/DevOps + Dueño de negocio | Política aprobada + acta de restauración de prueba |
| 6 | H-02 (contención) | Bloquear temporalmente edición de `BaseUrl`/`SecretKey`/`TokenEndpoint` a `System_Admin`; validar `https` y bloqueo de rangos privados/metadatos en cliente de integraciones; deshabilitar test de conexión fuera de Development o restringirlo; revisar conexiones activas en producción | M | Dev Backend + DevOps | Pruebas de conexión a destino no permitido rechazadas; revisión de conexiones existentes |
| 7 | H-05 (base) | Definir y registrar eventos mínimos de seguridad: login exitoso, fallo/denegación relevante, cambios administrativos; usar `UserID` real y `ImpersonationLogID` cuando aplique; no duplicar `Log_Impersonation`; definir retención | M/L | Arquitecto + Dev Backend + Seguridad | Especificación de eventos + implementación mínima con pruebas; consulta de ejemplo para auditoría |

---

## 2. Fase 1 — Remediación estructural (15–45 días)

| Orden | Hallazgo | Acción propuesta | Esfuerzo | Responsable sugerido | Criterio de cierre / evidencia |
|---:|---|---|---:|---|---|
| 8 | H-02 (definitiva) | Lista blanca de dominios/proveedores, secretos asociados con nombres predefinidos/validados por proveedor, bloqueo de IP privadas/loopback/metadatos, control de redirecciones, restricción de egress/VNet/Private Endpoint y revisión de `SecretKey`/`AuthHeaderName`/`TokenEndpoint` | M/L | Arquitecto + DevOps | Pruebas de SSRF/exfiltración bloqueadas; inventario de conexiones y secretos aprobado |
| 9 | H-08 | Revocación efectiva de circuitos Blazor: comprobar cuenta activa/versión de sesión en operaciones sensibles o por intervalo corto; invalidar circuitos al desactivar/cerrar sesión; proteger logout con antiforgery o justificar diseño; prueba local | M | Dev Blazor/Backend | Prueba local de desactivación de cuenta con circuito abierto y denegación efectiva; logout protegido |
| 10 | H-09 | Redactar PII en logs/notas (documento, correo, nombre), evitar PII en query string (`documento` y token externo si es viable), configurar telemetry initializer/scrubbing o desactivar captura de query strings, revisar retención de logs/App Insights | S/M | Dev Backend + Seguridad + DPO | Revisión de nuevos logs/URLs; consulta de ejemplo en Application Insights sin PII; guía de logging seguro |
| 11 | H-10 | Añadir cabeceras de seguridad (CSP compatible, `frame-ancestors`, `nosniff`, `Referrer-Policy`, `Permissions-Policy`) y validar HSTS/HTTPS en todos los entornos; documentar excepciones (Radzen/fuentes) | S/M | Dev Web + Seguridad | Prueba con `curl -I`/navegador y evidencia de cabeceras; regresión visual |
| 12 | H-11 | Depurar reglas de firewall SQL históricas; evaluar Private Endpoint/VNet para SQL y Key Vault; restringir App Service/SCM/WAF/Access Restrictions; deshabilitar FTP si no se usa; revisar necesidad del hostname por defecto | M/L | DevOps Azure + Seguridad | Inventario de red aprobado; cambios verificados en Azure read-only; prueba de conectividad legítima |
| 13 | H-12 | Política de rotación/expiración por secreto; configurar expiración/alertas y automatización con Key Vault + Managed Identity; documentar procedimiento de emergencia y responsables | M | DevOps Azure + dueños de integraciones | Matriz de secretos con dueño, fecha de rotación y alerta; evidencia de rotación en ensayo controlado |
| 14 | H-13 | Aplicar antiforgery a endpoints mutantes autenticados o configurar filtro global con excepciones justificadas; documentar `SameSite=Lax` como control compensatorio si no se aplica | S/M | Dev Backend | Pruebas de rechazo sin token y aceptación con token; inventario de excepciones |
| 15 | H-14 | Rate limiting particionado por IP/usuario/endpoint para auth, API y portal externo; límites específicos y alertas de 429/abuso | S/M | Dev Backend + DevOps | Configuración y pruebas de límites; monitoreo/alertas |
| 16 | H-15 | Inventario formal de tratamientos con DPO; definir retención/eliminación por tabla, log, notificación, PDF y backup; limpieza automática donde aplique; minimizar HTML/PDF duplicado | M/L | DPO + Arquitecto + Dev/DBA | Política de retención aprobada y job/consulta de verificación; evidencia de minimización |

---

## 3. Fase 2 — Baja severidad y madurez (45–90 días)

| Orden | Hallazgo | Acción propuesta | Esfuerzo | Responsable sugerido | Criterio de cierre |
|---:|---|---|---:|---|---|
| 17 | H-16 | Mapear excepciones de dominio a mensajes seguros + `traceId`; no devolver `exception.Message` ni detalles de Graph al cliente | S | Dev Backend | Pruebas de respuestas de error sin detalles internos |
| 18 | H-17 | Neutralizar fórmulas en CSV exportado y escapar correctamente todos los campos | S | Dev Frontend/Backend | Prueba con valores `=`, `+`, `-`, `@` y comillas/punto y coma |
| 19 | H-18 | Inventario/SCA de JS, versiones/hashes, CSP de recursos; evaluar autoalojar fuentes o retirar import externo en correos | S | Dev Web + Seguridad | Inventario y escaneo periódico; decisión documentada sobre fuentes |
| 20 | H-19 | Retirar código/configuración de autenticación local no usada y documentar/normalizar valores `Local` con migración autorizada si aplica | S | Dev Backend + Arquitecto | Búsqueda sin call sites y decisión documentada |
| 21 | H-20 | Validar transporte Blazor/WebSockets/HTTP2 y health check; configurar y documentar según necesidad operativa | S | DevOps + Dev Web | Prueba de circuito/health check y configuración documentada |
| 22 | H-21 | Recopilar y anexar evidencias corporativas de Entra/Azure/DPO listadas en `05-evidencias-para-auditoria.md` | S | Seguridad corporativa / Entra / Azure / DPO | Paquete de evidencias firmado y archivado |

---

## 4. Matriz resumida de responsables

| Rol | Responsabilidad principal en remediación |
|---|---|
| **Arquitecto / Dev Backend** | H-01, H-02, H-03, H-04, H-05, H-08, H-09, H-13, H-16, H-17 |
| **Dev Web / Blazor** | H-08, H-10, H-08 (UI), H-17 |
| **DevOps Azure / DBA** | H-01 (red), H-06, H-07, H-11, H-12, H-14, H-20 |
| **Seguridad corporativa / SOC** | H-06, H-11, H-21, alertas y evidencias Entra/Azure |
| **Microsoft Entra / Exchange** | MFA/CA, App registration, redirect URIs, Graph RBAC, sign-in logs |
| **Responsable de Protección de Datos / Legal** | H-09 (privacidad), H-15, DAT-01/DAT-05/DAT-07, validación de retención y proveedores |
| **QA** | Pruebas de regresión, autorización cross-company, pruebas locales de revocación/SSRF/CSRF |

---

## 5. Validación posterior recomendada (cuando se implemente)

1. **Pruebas automatizadas focalizadas** por hallazgo: autorización por rol de servicios Blazor, acceso cross-company, rechazo de SSRF/allowlist, antiforgery, cabeceras, scrubbing de PII, rotación de secretos y restauración.
2. **Pruebas locales autorizadas** (no producción): intento de cabeceras `X-Forwarded-*` falsas, desactivación de cuenta con circuito abierto, intento de acceso a IDs de otra empresa, conexión a destino no permitido, ausencia de token antiforgery, verificación de cabeceras HTTP.
3. **Revisión de configuración Azure** read-only post-cambio: diagnostic settings, SQL auditing, Defender, firewall, private endpoints, Key Vault, certificados y alertas.
4. **Regresión funcional** del Objetivo de Gestión Vacacional y portales críticos; no mezclar cambios de seguridad con refactors funcionales sin control.
5. **Actualización de esta documentación** y del paquete de evidencias antes de la auditoría corporativa.

---

## 6. Nota sobre cumplimiento

Ningún hallazgo debe declararse cerrado sin evidencia verificable y aprobación del responsable. Cerrar H-01 a H-06 es condición mínima para presentar una postura de seguridad defendible; los controles administrados por Entra/Azure deben evidenciarse formalmente antes de afirmar cumplimiento de ASVS 5.0 o de controles corporativos.
