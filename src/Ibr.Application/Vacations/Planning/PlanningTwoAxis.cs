using Ibr.Application.Vacations.Planning.Contratos;

namespace Ibr.Application.Vacations.Planning;

/// <summary>
/// Motor puro de ritmo: presión de vencimiento, piso mensual y elección.
/// No depende de BD ni de reloj. Recibe FechaReferencia y es determinista.
/// </summary>
public static class MotorRitmoForma
{
    public const string ModoNormal = "Normal";
    public const string ModoVencimiento = "Vencimiento";
    public const string ModoReduccion = "Reduccion";
    public const string ModoInviable = "Inviable";
    public const string ModoAdelanto = "Adelanto";
    public const string ModoCubierto = "Cubierto";
    public const string ModoLibre = "Libre";
    public const string ModoUltimoMesLibre = "UltimoMesLibre";
    public const string ModoObligatoria = "Obligatoria";
    private const decimal UmbralPisoLibre = 15m;
    private const decimal UmbralReduccion = 15m;

    private static readonly IReadOnlyDictionary<string, int?> CapacidadesDefault =
        new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase)
        {
            ["gerencia"] = 7,
            ["subgerencia"] = 10,
            ["jefatura"] = 15,
            ["operativo"] = null
        };

    public static ResultadoRitmo Calcular(EntradaRitmo entrada) => CalcularInterno(entrada, null, null);

    /// <summary>Ãšnica entrada de simulación: bloques nuevos y existentes, contabilidad mes a mes.</summary>
    public static ImpactoPlan SimularPlan(EntradaSimulacion simulacion)
    {
        var baseRitmo = Calcular(simulacion.Base);
        var sInicial = baseRitmo.S;
        var advertencias = new List<AdvertenciaRitmo>(baseRitmo.Advertencias);
        var nuevos = simulacion.Bloques ?? [];
        var existentes = simulacion.Existentes ?? [];

        var diasBloque = nuevos.Sum(block => Math.Max(0, block.Fin.DayNumber - block.Inicio.DayNumber + 1));
        var bloquesValidos = nuevos.Where(block => block.Fin >= block.Inicio).ToList();
        if (nuevos.Any(block => block.Inicio < simulacion.Base.FechaReferencia))
        {
            advertencias.Add(new AdvertenciaRitmo(
                "Info",
                "FECHA_ANTERIOR_REFERENCIA",
                RequiereJustificacion: false,
                new Dictionary<string, string>()));
        }

        var existentesNormalizados = existentes.Where(block => block.Fin >= block.Inicio).ToList();
        var todos = bloquesValidos.Concat(existentesNormalizados).ToList();

        var mesesAfectados = todos
            .SelectMany(block => DiasPorMes(block.Inicio, block.Fin))
            .Select(item => item.Mes)
            .Distinct()
            .OrderBy(mes => mes)
            .ToList();

        var curvaBase = baseRitmo.CurvaPiso.ToDictionary(item => item.Mes);
        var impactoMeses = new List<ImpactoMesSimulacion>();
        var curvaPosterior = new List<CurvaPisoItem>();
        var deltaPiso = new List<DeltaPisoMes>();
        decimal s = sInicial;
        int lastAffected = -1;
        int k = CapacidadComoda(baseRitmo.CapacidadMensualNivel, simulacion.Base.CapacidadComodaMaxima);

        for (int index = 0; index < baseRitmo.CurvaPiso.Count; index++)
        {
            var punto = baseRitmo.CurvaPiso[index];
            int mesesRestantes = baseRitmo.M - index;
            decimal piso = mesesRestantes <= 0 ? s : (s <= 0m ? 0m : Math.Ceiling(s / mesesRestantes));
            int tomados = todos
                .SelectMany(block => DiasPorMes(block.Inicio, block.Fin))
                .Where(item => item.Mes == punto.Mes)
                .Sum(item => item.Dias);
            int existentesMes = existentesNormalizados
                .SelectMany(block => DiasPorMes(block.Inicio, block.Fin))
                .Where(item => item.Mes == punto.Mes)
                .Sum(item => item.Dias);
            if (tomados > 0) lastAffected = index;
            decimal excedente = Math.Max(0m, tomados - piso);
            int diasMes = CalendarDaysInMonth(punto.Mes, simulacion.Base.FechaReferencia, simulacion.Base.FechaLimite);
            int holgura = HolguraMeses(s, mesesRestantes, k);
            string zona = Zona(piso, s, mesesRestantes, k, baseRitmo.CapacidadMensualNivel, diasMes, baseRitmo.M == 1);
            if (zona != ModoInviable && piso > 0m && tomados >= piso)
            {
                zona = ModoCubierto;
            }

            decimal obligatorio = zona == ModoObligatoria ? piso : 0m;
            decimal eleccion = zona is ModoInviable or ModoCubierto
                ? 0m
                : Eleccion(simulacion.Base.MaxDiasEleccion, simulacion.Base.SaldoUsable, s, piso);
            impactoMeses.Add(new ImpactoMesSimulacion(
                punto.Mes, tomados, piso, tomados >= piso, excedente,
                obligatorio, eleccion, zona, existentesMes, holgura));
            if (curvaBase.TryGetValue(punto.Mes, out var before))
            {
                deltaPiso.Add(new DeltaPisoMes(punto.Mes, before.Piso, piso, piso - before.Piso));
            }

            s = Math.Max(0m, s - tomados);
        }

        for (int index = 0; index < impactoMeses.Count; index++)
        {
            impactoMeses[index] = impactoMeses[index] with
            {
                MinimoEsteMes = impactoMeses[index].Piso,
                MinimoMesSiguiente = index + 1 < impactoMeses.Count ? impactoMeses[index + 1].Piso : 0m
            };
        }

        for (int index = 0; index < impactoMeses.Count; index++)
        {
            impactoMeses[index] = impactoMeses[index] with
            {
                MinimoEsteMes = impactoMeses[index].Piso,
                MinimoMesSiguiente = index + 1 < impactoMeses.Count ? impactoMeses[index + 1].Piso : 0m
            };
        }

        var sPosterior = s;
        var mPosterior = baseRitmo.M - (lastAffected + 1);
        if (lastAffected >= 0)
        {
            var inicioPosterior = baseRitmo.CurvaPiso[lastAffected].Mes.AddMonths(1);
            for (int offset = 0; offset < Math.Max(0, mPosterior); offset++)
            {
                var mes = inicioPosterior.AddMonths(offset);
                int mesesRestantes = mPosterior - offset;
                decimal piso = mesesRestantes <= 0 ? sPosterior : (sPosterior <= 0m ? 0m : Math.Ceiling(sPosterior / mesesRestantes));
                int dias = CalendarDaysInMonth(mes, simulacion.Base.FechaReferencia, simulacion.Base.FechaLimite);
                int holgura = HolguraMeses(sPosterior, mesesRestantes, k);
                var zona = Zona(piso, sPosterior, mesesRestantes, k, baseRitmo.CapacidadMensualNivel, dias, baseRitmo.M == 1);
                curvaPosterior.Add(new CurvaPisoItem(
                    mes,
                    piso,
                    zona != ModoInviable,
                    zona == ModoInviable ? "MES_EXCEDIDO" : null,
                    zona == ModoObligatoria ? piso : 0m,
                    zona == ModoInviable ? 0m : Eleccion(simulacion.Base.MaxDiasEleccion, simulacion.Base.SaldoUsable, sPosterior, piso),
                    zona,
                    dias,
                    Recomendado(zona, sPosterior, simulacion.Base.BloqueRecomendado, baseRitmo.CapacidadMensualNivel),
                    holgura));
            }
        }

        for (int index = 0; index < curvaPosterior.Count; index++)
        {
            curvaPosterior[index] = curvaPosterior[index] with
            {
                MinimoEsteMes = curvaPosterior[index].Piso,
                MinimoMesSiguiente = index + 1 < curvaPosterior.Count ? curvaPosterior[index + 1].Piso : 0m
            };
        }

        return new ImpactoPlan(
            diasBloque,
            mesesAfectados,
            impactoMeses,
            sPosterior,
            Math.Max(0, mPosterior),
            curvaPosterior,
            deltaPiso,
            advertencias);
    }

    private static ResultadoRitmo CalcularInterno(EntradaRitmo entrada, decimal? sOverride, int? mOverride)
    {
        var supuestos = new List<SupuestoRitmo>
        {
            new("SeparacionMinimaDias", entrada.SeparacionMinimaDias.ToString(), "Parámetro configurable"),
            new("MesesVencimiento", entrada.MesesVencimiento.ToString(), "Parámetro configurable"),
            new("MaxDiasEleccion", entrada.MaxDiasEleccion.ToString(), "Parámetro configurable"),
            new("TasaDevengoMensual", entrada.TasaDevengoMensual.ToString("0.##"), "AccrualPolicy existente"),
            new("Nivel", entrada.Nivel ?? "operativo", "Entrada")
        };

        var advertencias = new List<AdvertenciaRitmo>();
        decimal sRaw = Math.Max(0m, sOverride ?? entrada.DiasEnRiesgo);
        decimal s = Math.Floor(sRaw);
        if (sRaw - s > 0.0001m)
        {
            advertencias.Add(new AdvertenciaRitmo(
                "Info",
                "FRACCION_DIA_BUK",
                RequiereJustificacion: false,
                new Dictionary<string, string> { ["dias"] = sRaw.ToString("0.##") }));
        }

        string? nivel = NormalizarNivel(entrada.Nivel);
        if (nivel is null)
        {
            nivel = "operativo";
            advertencias.Add(new AdvertenciaRitmo(
                "Advertir",
                "NIVEL_NO_DETERMINADO",
                RequiereJustificacion: false,
                new Dictionary<string, string>()));
        }

        var capacidades = entrada.CapacidadesPorNivel ?? CapacidadesDefault;
        int? capacidadNivel = capacidades.TryGetValue(nivel, out var cap) ? cap : null;

        var (m, incluyeActual) = CalcularM(entrada, s, mOverride);
        decimal saldo = Math.Max(0m, entrada.SaldoUsable);

        if (saldo <= 0m && entrada.TasaDevengoMensual > 0m && s > 0m)
        {
            decimal mesesCobertura = s / entrada.TasaDevengoMensual;
            int mesesNecesarios = (int)Math.Ceiling(mesesCobertura);
            var fechaCobertura = entrada.FechaReferencia.AddMonths(Math.Max(0, mesesNecesarios));
            decimal saldoProyectado = entrada.TasaDevengoMensual * m - s;
            decimal noCubierto = Math.Max(0m, -saldoProyectado);
            advertencias.Add(new AdvertenciaRitmo(
                "Justificar",
                "ADELANTO_NO_CUBIERTO",
                RequiereJustificacion: noCubierto > 0m,
                new Dictionary<string, string>
                {
                    ["saldoProyectado"] = saldoProyectado.ToString("0.##"),
                    ["noCubierto"] = noCubierto.ToString("0.##")
                }));

            var mensajeAdelanto = new MensajePrincipal(
                "ADELANTO",
                noCubierto > 0m
                    ? $"El adelanto de {s:0.##} días se cubre en {fechaCobertura:MM/yyyy}; al cierre faltan {noCubierto:0.##} días. Justifica el faltante."
                    : $"El adelanto de {s:0.##} días se cubre en {fechaCobertura:MM/yyyy} sin déficit al cierre.",
                noCubierto > 0m ? "Justificar" : "Info",
                new Dictionary<string, string> { ["fechaCobertura"] = fechaCobertura.ToString("yyyy-MM-dd") });

            return new ResultadoRitmo(
                ModoAdelanto,
                s,
                m,
                0m,
                0m,
                [],
                null,
                0m,
                capacidadNivel,
                new AdelantoRitmo(fechaCobertura, saldoProyectado, noCubierto),
                mensajeAdelanto,
                advertencias,
                supuestos);
        }

        var meses = ConstruirMeses(entrada, m, incluyeActual);
        var curva = new List<CurvaPisoItem>(meses.Count);
        decimal pisoActual = 0m;
        int k = CapacidadComoda(capacidadNivel, entrada.CapacidadComodaMaxima);
        foreach (var mes in meses)
        {
            int mesesRestantes = m - mes.Offset;
            decimal piso = mesesRestantes <= 0 ? s : (s <= 0m ? 0m : Math.Ceiling(s / mesesRestantes));
            int diasMes = CalendarDaysInMonth(mes.Mes, entrada.FechaReferencia, entrada.FechaLimite);
            int holgura = HolguraMeses(s, mesesRestantes, k);
            string zona = Zona(piso, s, mesesRestantes, k, capacidadNivel, diasMes, m == 1);
            decimal obligatorio = zona == ModoObligatoria ? piso : 0m;
            decimal eleccion = zona == ModoInviable
                ? 0m
                : Eleccion(entrada.MaxDiasEleccion, saldo, s, piso);
            decimal recomendado = Recomendado(zona, s, entrada.BloqueRecomendado, capacidadNivel);
            if (mes.Offset == 0) pisoActual = piso;
            curva.Add(new CurvaPisoItem(
                mes.Mes,
                piso,
                zona != ModoInviable,
                zona == ModoInviable ? "PISO_EXCEDE_DIAS_MES" : zona == ModoLibre && m == 1 && piso > UmbralPisoLibre ? "SIN_PISO_MES_UNICO" : null,
                obligatorio,
                eleccion,
                zona,
                diasMes,
                recomendado,
                holgura));
        }

        for (int index = 0; index < curva.Count; index++)
        {
            curva[index] = curva[index] with
            {
                MinimoEsteMes = curva[index].Piso,
                MinimoMesSiguiente = index + 1 < curva.Count ? curva[index + 1].Piso : 0m
            };
        }

        for (int index = 0; index < curva.Count; index++)
        {
            curva[index] = curva[index] with
            {
                MinimoEsteMes = curva[index].Piso,
                MinimoMesSiguiente = index + 1 < curva.Count ? curva[index + 1].Piso : 0m
            };
        }

        decimal eleccionActual = Eleccion(entrada.MaxDiasEleccion, saldo, s, pisoActual);
        var ultimoViable = curva.LastOrDefault(item => item.Zona != ModoInviable)?.Mes;
        var ultimoRecuperable = UltimoRecuperable(curva, m, s, capacidadNivel);
        int mesesAntesReduccion = curva.FindIndex(item => item.Zona != ModoObligatoria);
        if (mesesAntesReduccion < 0) mesesAntesReduccion = 0;
        decimal capacidadTotal = capacidadNivel is { } capacidad ? capacidad * m : 0m;
        decimal perdidaEstimada = capacidadNivel is null ? 0m : Math.Max(0m, s - capacidadTotal);
        decimal perdidaInevitable = curva.Any(item => item.Zona == ModoInviable)
            ? Math.Max(0m, s - curva.Sum(item => item.DiasDisponibles))
            : 0m;
        int n = k > 0 ? (int)Math.Ceiling(s / k) : 0;
        var zonaActual = curva.FirstOrDefault()?.Zona ?? ModoCubierto;
        var modo = s <= 0m ? ModoCubierto : zonaActual;
        var fechaLimite = curva.LastOrDefault(item => item.Zona is ModoLibre or ModoUltimoMesLibre)?.Mes;
        var holguraActual = curva.FirstOrDefault()?.HolguraMeses ?? (m - n);

        var mensaje = ConstruirMensaje(
            modo,
            s,
            pisoActual,
            eleccionActual,
            curva,
            perdidaEstimada,
            capacidadNivel,
            ultimoRecuperable,
            holguraActual,
            fechaLimite,
            entrada.BloqueRecomendado,
            entrada.AvisoUltimoMesLibre);

        return new ResultadoRitmo(
            modo,
            s,
            m,
            pisoActual,
            eleccionActual,
            curva,
            ultimoViable,
            perdidaInevitable,
            capacidadNivel,
            null,
            mensaje,
            advertencias,
            supuestos,
            ultimoRecuperable,
            mesesAntesReduccion,
            perdidaEstimada,
            holguraActual,
            fechaLimite,
            k,
            n);
    }

    private static (int M, bool IncluyeActual) CalcularM(EntradaRitmo entrada, decimal s, int? overrideM)
    {
        if (overrideM is { } forced) return (Math.Max(0, forced), forced > 0);
        var limite = LimitePlanificable(entrada.FechaLimite);
        if (limite < entrada.FechaReferencia) return (0, false);
        int conActual = (limite.Year - entrada.FechaReferencia.Year) * 12
            + limite.Month - entrada.FechaReferencia.Month + 1;
        if (conActual <= 0) return (0, false);
        int pisoConActual = s <= 0m ? 0 : (int)Math.Ceiling(s / conActual);
        int disponibles = DiasDisponiblesMesActual(entrada.FechaReferencia, limite);
        if (disponibles >= pisoConActual)
        {
            return (conActual, true);
        }

        return (Math.Max(0, conActual - 1), false);
    }

    private static DateOnly LimitePlanificable(DateOnly limite) =>
        limite.Day == 1 ? limite.AddDays(-1) : limite;

    private static MensajePrincipal ConstruirMensaje(
        string modo,
        decimal s,
        decimal piso,
        decimal eleccion,
        IReadOnlyList<CurvaPisoItem> curva,
        decimal perdidaEstimada,
        int? capacidad,
        DateOnly? ultimoRecuperable,
        decimal holgura,
        DateOnly? fechaLimite,
        int bloqueRecomendado,
        bool avisoUltimoMesLibre)
    {
        if (modo == ModoInviable)
            return new MensajePrincipal(
                "INVIABLE",
                $"El piso supera los días disponibles. Toma hasta {Math.Min((int)s, capacidad ?? (int)s)} días este mes; la pérdida es inevitable.",
                "Bloquear",
                new Dictionary<string, string>
                {
                    ["piso"] = piso.ToString("0.##"),
                    ["recomendado"] = Math.Min((int)s, capacidad ?? (int)s).ToString()
                });

        if (modo == ModoReduccion)
        {
            var punto = curva.FirstOrDefault();
            var recomendado = punto?.Recomendado ?? Math.Min(capacidad ?? (int)s, (int)s);
            return new MensajePrincipal(
                "REDUCCION",
                "Cada día que tomes reduce la pérdida estimada.",
                "Justificar",
                new Dictionary<string, string>
                {
                    ["recomendado"] = recomendado.ToString("0.##"),
                    ["perdida"] = perdidaEstimada.ToString("0.##")
                });
        }

        var siguiente = fechaLimite is { } limite
            ? curva.FirstOrDefault(item => item.Mes > limite)
            : null;
        var pisoSiguiente = siguiente?.Piso ?? piso;

        if (modo == ModoUltimoMesLibre)
        {
            var texto = avisoUltimoMesLibre
                ? $"Puedes planificar bajo el piso este mes. Desde el mes siguiente hay mínimo de {pisoSiguiente:0.##} días."
                : "Puedes planificar bajo el piso este mes.";
            return new MensajePrincipal(
                "ULTIMO_MES_LIBRE",
                texto,
                "Advertir",
                new Dictionary<string, string>
                {
                    ["pisoSiguiente"] = pisoSiguiente.ToString("0.##"),
                    ["holgura"] = holgura.ToString()
                });
        }

        if (modo == ModoLibre)
        {
            var recomendado = (int)Math.Min(bloqueRecomendado, s);
            var texto = fechaLimite is { } libreHasta
                ? $"Empieza con un bloque de {recomendado} días. Puedes esperar hasta {libreHasta:MM/yyyy}; ese mes el mínimo será {pisoSiguiente:0.##}."
                : $"Empieza con un bloque de {recomendado} días. No hay mínimo obligatorio este mes.";
            return new MensajePrincipal(
                "LIBRE",
                texto,
                "Info",
                new Dictionary<string, string>
                {
                    ["recomendado"] = recomendado.ToString(),
                    ["fechaLimite"] = fechaLimite?.ToString("yyyy-MM-dd") ?? string.Empty,
                    ["pisoSiguiente"] = pisoSiguiente.ToString("0.##"),
                    ["holgura"] = holgura.ToString()
                });
        }

        if (modo == ModoObligatoria)
            return new MensajePrincipal(
                "OBLIGATORIA",
                $"Planifica {piso:0.##} días este mes. Elección libre: {eleccion:0.##} días.",
                "Info",
                new Dictionary<string, string>
                {
                    ["piso"] = piso.ToString("0.##"),
                    ["eleccion"] = eleccion.ToString("0.##"),
                    ["holgura"] = holgura.ToString()
                });

        if (modo == ModoCubierto)
            return new MensajePrincipal("CUBIERTO", "Periodo cubierto. No hay días obligatorios.", "Ok", new Dictionary<string, string>());

        return new MensajePrincipal(
            "RITMO",
            $"Planifica {piso:0.##} días este mes. Elección libre: {eleccion:0.##} días.",
            "Info",
            new Dictionary<string, string> { ["piso"] = piso.ToString("0.##") });
    }
    private static IReadOnlyList<(int Offset, DateOnly Mes)> ConstruirMeses(EntradaRitmo entrada, int m, bool incluyeActual)
    {
        if (m <= 0) return [];
        var inicio = MesInicio(entrada.FechaReferencia);
        if (!incluyeActual) inicio = inicio.AddMonths(1);
        return Enumerable.Range(0, m).Select(offset => (offset, inicio.AddMonths(offset))).ToList();
    }

    private static decimal Eleccion(decimal maxDias, decimal saldo, decimal s, decimal piso) =>
        Math.Max(0m, Math.Min(Math.Min(maxDias, saldo - piso), s - piso));

    private static int CapacidadComoda(int? capacidad, int maxima) =>
        capacidad is { } cap ? Math.Min(maxima, cap) : maxima;

    private static int HolguraMeses(decimal s, int mesesRestantes, int k) =>
        mesesRestantes - (k > 0 && s > 0m ? (int)Math.Ceiling(s / k) : 0);

    private static string Zona(
        decimal piso,
        decimal s,
        int mesesRestantes,
        int k,
        int? capacidad,
        int diasDisponibles,
        bool mesUnico)
    {
        if (s <= 0m) return ModoCubierto;
        if (piso > diasDisponibles) return ModoInviable;
        if (mesUnico && piso > UmbralPisoLibre) return ModoLibre;
        if (piso > UmbralReduccion) return ModoReduccion;
        if (capacidad is { } cap && piso > cap) return ModoReduccion;

        int holgura = HolguraMeses(s, mesesRestantes, k);
        if (holgura >= 2) return ModoLibre;
        if (holgura == 1) return ModoUltimoMesLibre;
        return ModoObligatoria;
    }

    private static decimal Recomendado(string zona, decimal s, int bloqueRecomendado, int? capacidad) =>
        zona == ModoLibre
            ? Math.Min(bloqueRecomendado, s)
            : zona == ModoReduccion ? Math.Min(UmbralReduccion, s) : 0m;

    private static DateOnly? UltimoRecuperable(IReadOnlyList<CurvaPisoItem> curva, int m, decimal s, int? capacidad)
    {
        if (capacidad is null) return curva.LastOrDefault(item => item.Zona != ModoInviable)?.Mes;
        DateOnly? last = null;
        for (int k = 0; k < curva.Count; k++)
        {
            int restantes = m - k;
            decimal piso = restantes <= 0 ? s : Math.Ceiling(s / restantes);
            if (piso <= capacidad.Value) last = curva[k].Mes;
        }

        return last;
    }

    private static int DiasDisponiblesMesActual(DateOnly referencia, DateOnly limite)
    {
        var finMes = new DateOnly(referencia.Year, referencia.Month, DateTime.DaysInMonth(referencia.Year, referencia.Month));
        var fin = finMes < limite ? finMes : limite;
        return Math.Max(0, fin.Day - referencia.Day);
    }

    private static int CalendarDaysInMonth(DateOnly mes, DateOnly referencia, DateOnly limite)
    {
        if (mes.Year == referencia.Year && mes.Month == referencia.Month)
        {
            var finMes = new DateOnly(mes.Year, mes.Month, DateTime.DaysInMonth(mes.Year, mes.Month));
            var fin = finMes < limite ? finMes : limite;
            return Math.Max(0, fin.Day - referencia.Day);
        }

        if (mes.Year == limite.Year && mes.Month == limite.Month)
        {
            return limite.Day;
        }

        return DateTime.DaysInMonth(mes.Year, mes.Month);
    }

    private static DateOnly MesInicio(DateOnly fecha) => new(fecha.Year, fecha.Month, 1);

    private static IEnumerable<(DateOnly Mes, int Dias)> DiasPorMes(DateOnly inicio, DateOnly fin)
    {
        var cursor = inicio;
        while (cursor <= fin)
        {
            var mes = MesInicio(cursor);
            var finMes = new DateOnly(mes.Year, mes.Month, DateTime.DaysInMonth(mes.Year, mes.Month));
            var finTramo = finMes < fin ? finMes : fin;
            yield return (mes, finTramo.DayNumber - cursor.DayNumber + 1);
            cursor = finTramo.AddDays(1);
        }
    }

    private static string? NormalizarNivel(string? nivel)
    {
        if (string.IsNullOrWhiteSpace(nivel)) return null;
        return nivel.Trim().ToLowerInvariant() switch
        {
            "gerencia" => "gerencia",
            "subgerencia" => "subgerencia",
            "jefatura" => "jefatura",
            "operativo" => "operativo",
            _ => null
        };
    }
}

