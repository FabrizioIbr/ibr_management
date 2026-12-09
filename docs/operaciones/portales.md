# Cómo crear un portal nuevo

1. **Registro en BD**: fila en `Portals` con `Code` único (ej. `mi-portal`) y estado activo.
2. **Secciones**: filas en `PortalSections` con `Route` (ej. `/mi-portal/dashboard`) y orden.
3. **Área y política**: constante en `PortalArea` con el `Code`; política en `PortalPolicies`
   (`PortalAccessRequirement`) y registro en `Program`.
4. **Acceso**: rol del portal o asignación en `UserPortals`. Sin acceso → 403/redirección.
5. **Carpeta**: `src/Ibr.Web/Portals/MiPortal/{Pages,Components,Services}`.
6. **Página**: `@page` igual a la `Route`, `@layout PortalLayout`, inicia con `<PageHeader>`.
7. **Guard**: cualquier acción de escritura llama a `EnsureCanWriteAsync` en el servicio.
8. **Read-only**: bajo suplantación no se permite escribir; el servidor es la autoridad.
9. **Pruebas**: matriz de autorización (sin sesión 401, sin portal 403, recurso ajeno 404),
   lectura/escritura por rol y denegación bajo suplantación.
10. **Documentación**: añade el portal a `docs/operaciones/portales.md` y su decisión si introduce un patrón nuevo.

Regla: el portal no importa componentes de otro; lo común se mueve a `Shared` con su comentario de uso.
