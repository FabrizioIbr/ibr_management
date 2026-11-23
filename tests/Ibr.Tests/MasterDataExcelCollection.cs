using Xunit;

namespace Ibr.Tests;

/// <summary>
/// Las pruebas que abren ClosedXML redirigen TEMP/TMP a una carpeta propia. Como esa variable es
/// global al proceso, se ejecutan en serie para que no se pisen entre sí.
/// </summary>
[CollectionDefinition("MasterDataExcel", DisableParallelization = true)]
public sealed class MasterDataExcelCollection;
