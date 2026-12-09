# Documentación — Ibr.Management

Índice central. Cada tema tiene una **fuente oficial**; los documentos históricos o superados se
conservan en `docs/historico/` y no son fuente vigente.

## Fuentes oficiales por tema

| Tema | Fuente oficial | Notas |
|---|---|---|
| Arquitectura | [`arquitectura/README.md`](arquitectura/README.md) | Diagramas C4 y flujo técnico. Especificación Ledger: [`arquitectura/especificacion-ledger-vacacional.md`](arquitectura/especificacion-ledger-vacacional.md). |
| Base de datos (auditoría) | [`database/README.md`](database/README.md) | Auditoría integral cerrada; cifras actualizadas a scripts existentes, estado de aplicación no verificado. |
| Diccionario de datos | [`database/02-diccionario-datos.md`](database/02-diccionario-datos.md) | Fuente oficial. El anterior [`historico/diccionario-datos.md`](historico/diccionario-datos.md) está superado. |
| Convenciones | [`estandares/convenciones.md`](estandares/convenciones.md) | Nombres, componentes, datos y pruebas. |
| UI/UX | [`estandares/ui-standards.md`](estandares/ui-standards.md) | Radzen, `SchemaDataGrid`, `SchemaForm`. |
| Estructura del repositorio | [`estandares/estructura.md`](estandares/estructura.md) | Carpetas, capas y anatomía de portales. |
| Portales | [`operaciones/portales.md`](operaciones/portales.md) | Cómo crear un portal. |
| Despliegue | [`operaciones/despliegue.md`](operaciones/despliegue.md) | Publicación, Key Vault, rollback. |
| Deuda conocida | [`operaciones/deuda.md`](operaciones/deuda.md) | Pendientes técnicos declarados. |
| Decisiones (ADR) | [`decisiones/`](decisiones/) | 001–006. |
| Integraciones | [`integraciones/`](integraciones/) | Motor de conexiones. |
| Módulo vacaciones | [`modulos/vacaciones/`](modulos/vacaciones/) | Reglas, operación Buk/Ledger y precisión decimal. |
| Módulo ceses y liquidaciones | [`modulos/ceses-liquidaciones/`](modulos/ceses-liquidaciones/) | Modelo de datos y normalización de periodo. |
| Módulo administración | [`modulos/administracion/`](modulos/administracion/) | Auditorías Zoho y optimización serverless. |
| Módulo indicadores | [`modulos/indicadores/`](modulos/indicadores/) | Política mensual. |
| Auditoría | [`auditoria/`](auditoria/) | Auditorías estructurales, de datos y de gobierno. |
| Herramientas y SQL operativo | [`../tools/README.md`](../tools/README.md) � [`../db/queries/README.md`](../db/queries/README.md) � [`../db/operaciones/README.md`](../db/operaciones/README.md) | Utilidades, consultas read-only y operaciones manuales. |
| Histórico | [`historico/`](historico/) | Documentos cerrados o superados. Se conservan sin reescribir. |

## Reglas de vigencia

- **Vigente:** se actualiza y es la fuente oficial del tema.
- **Histórico:** se conserva fiel a su fecha; puede incluir una nota de vigencia.
- **Supersedido:** existe un documento oficial que lo reemplaza; se conserva como referencia.
- **Pendiente de validación:** requiere confirmación funcional o de negocio antes de tomarse como regla.

## Datos contractuales

- `docs/arquitectura/data_master.xlsx` es un insumo de datos (importación C1 retirada), **no** documentación.
  Su ruta es contractual y no debe moverse.
- Los Excel históricos de reconstrucción (`macro_indemnizable.xlsm`,
  `vacaciones_acumuladas_compensadas.xlsx`) y los CSV de `db/db_queries/` están excluidos del
  repositorio y custodiados aparte (ver `auditoria/01b-desvinculacion-datos.md` y `auditoria/02-custodia-evidencias.md`).

## Documentos superados o históricos destacados

- `historico/diccionario-datos.md` → reemplazado por `database/02-diccionario-datos.md`.
- `historico/auditoria-estructura.md` → auditoría de un estado anterior de `Ibr.Web`.
- `historico/ledger-vacacional/` → Fase 1 (exploración/ADR) del Ledger V2.
- `historico/ceses-liquidaciones/` → descubrimiento, diagnóstico y bitácoras de implementación.
- `historico/vacaciones/` → cierres y certificaciones de fases anteriores.
