# Decisión: suplantación de solo lectura absoluta

No hay flags de escritura, ni motivo, ni excepciones por portal. Bajo suplantación toda
mutación se deniega en el servidor (API y servicios Blazor). El ciclo de vida del log
(inicio, renovación con tope de 90 min, cierre) es la única escritura permitida.
