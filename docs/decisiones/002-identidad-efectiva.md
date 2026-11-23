# Decisión: identidad efectiva vs actor

- **Ver y operar** el portal usa el **usuario efectivo** (`ICurrentUserAccessor`).
- **Gestionar suplantación y auditar** usa al **actor** (claims de la cookie).
- El claim de suplantación es caché; la fuente de verdad es `Log_Impersonation`.
- Bajo suplantación, el acceso es de solo lectura absoluta.
