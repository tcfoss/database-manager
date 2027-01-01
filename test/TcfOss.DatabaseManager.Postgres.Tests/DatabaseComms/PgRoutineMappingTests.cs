using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgRoutineMappingTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task MapsFunctionsProceduresAndTheirParsedBodies()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();

        PgRoutineMappingResult result = new PgRoutineMapper(_config, snapshot, scope).Map();

        Assert.Equal(10, result.Functions.Count);
        Assert.Single(result.Procedures);

        PgStoredFunction search = result.Functions.Values.Single(function => function.Name.Name == "search_available_books");
        Assert.Equal("search_term", search.Parameters[0].Name?.Name);
        Assert.Equal("VARCHAR", search.Parameters[0].DataType.ToSql());
        FunctionReturn.Table tableReturn = Assert.IsType<FunctionReturn.Table>(search.ReturnType);
        Assert.Equal(["book_id", "full_title", "title", "description", "authors", "genres"],
            tableReturn.Columns.Select(column => column.Name.Name));
        PgRoutineBody.StatementBody searchBody = Assert.IsType<PgRoutineBody.StatementBody>(search.Body);
        Assert.IsType<Select>(searchBody.Body);
        Assert.Equal("sql", search.Options?.Language.Name);
        Assert.Equal(PgRoutineVolatility.Stable, search.Options?.Volatility);
        Assert.Equal(1000f, search.Options?.Rows);

        PgStoredFunction standardBody = result.Functions.Values.Single(function => function.Name.Name == "title_similarity");
        Assert.IsType<Return>(standardBody.Body);
        Assert.Equal(PgRoutineVolatility.Immutable, standardBody.Options?.Volatility);

        PgStoredProcedure procedure = Assert.Single(result.Procedures.Values);
        Assert.Equal("refresh_book_rental_totals", procedure.Name.Name);
        Assert.IsType<PgRoutineBody.StatementBody>(procedure.Body);
        Assert.Equal("plpgsql", procedure.Options?.Language.Name);
    }

    [Fact]
    public async Task MapsDefaultsLeakproofAndRoutineSettingsFromCatalogAndDeparsedMetadata()
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        RoutineEntity row = snapshot.RoutinesById.Values.Single(routine => routine.Name == "get_late_charge");
        DeparsedObjectEntity definition = snapshot.DeparsedObjectsByObject[(PgSystemTableIds.Routine, row.RoutineId)];
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Routines =
            [
                .. rows.Routines.Select(routine => routine.RoutineId == row.RoutineId
                    ? Copy(routine, defaultCount: 1, leakproof: true, settings: ["search_path=library_activity"])
                    : routine)
            ],
            Deparsed = snapshot.Deparsed with
            {
                Objects =
                [
                    .. snapshot.Deparsed.Objects.Select(item => item.ObjectId == row.RoutineId
                        ? item with
                        {
                            Definition = definition.Definition.Replace(
                                "p_lateness_rate numeric)",
                                "p_lateness_rate numeric DEFAULT 1)",
                                StringComparison.Ordinal)
                        }
                        : item)
                ]
            }
        });

        PgRoutineMappingResult result = new PgRoutineMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();
        PgStoredFunction function = result.Functions.Values.Single(item => item.Name.Name == "get_late_charge");

        Assert.NotNull(function.Parameters[1].DefaultExpression);
        Assert.True(function.Options?.Leakproof);
        string sql = function.ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.Contains("LEAKPROOF", sql, StringComparison.Ordinal);
        var parser = new PgParser();
        CreateFunction parsed = Assert.IsType<CreateFunction>(
            parser.ParseStatement(new ParserState(parser.Grammar, [.. new PgLexer().Tokenize(sql)])));
        Assert.Contains(parsed.PgOptionsBeforeBody!, option => option is PgStatementRoutineOption.Leakproof);
        PgRoutineSetting.ToValues setting = Assert.IsType<PgRoutineSetting.ToValues>(
            Assert.Single(function.Options!.Settings));
        Assert.Equal("search_path", setting.Name.Values[0].Name);
        Assert.Equal("library_activity", Assert.IsType<Value.SingleQuotedString>(Assert.Single(setting.Values)).GetDecodedText());
    }

    [Fact]
    public async Task SkipsAggregateAndWindowRoutinesWithDiagnostics()
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Routines =
            [
                .. rows.Routines,
                new RoutineEntity
                {
                    RoutineId = 900_001,
                    Name = "user_aggregate",
                    SchemaId = _fixture.SchemaId("library_catalog"),
                    RoutineKind = 'a',
                    InputParameterTypeIds = [],
                    BodySource = ""
                },
                new RoutineEntity
                {
                    RoutineId = 900_002,
                    Name = "user_window",
                    SchemaId = _fixture.SchemaId("library_catalog"),
                    RoutineKind = 'w',
                    InputParameterTypeIds = [],
                    BodySource = ""
                }
            ]
        });

        PgRoutineMappingResult result = new PgRoutineMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();

        Assert.Collection(result.Diagnostics,
            diagnostic => Assert.Equal(("user_aggregate", "aggregate"), (diagnostic.Name.Name, diagnostic.Kind)),
            diagnostic => Assert.Equal(("user_window", "window function"), (diagnostic.Name.Name, diagnostic.Kind)));
    }

    [Theory]
    [InlineData('o', RoutineParameterDirection.ValueKind.Out)]
    [InlineData('b', RoutineParameterDirection.ValueKind.InOut)]
    public async Task MapsCatalogArgumentModesToParameterDirections(char mode, RoutineParameterDirection.ValueKind expected)
    {
        (PgDbRows rows, RoutineEntity routine) = await GetRowsAsync("get_late_charge");
        routine.AllParameterTypeIds = routine.InputParameterTypeIds;
        routine.ParameterModes = ['i', mode];

        PgStoredFunction function = MapFunction(rows, "get_late_charge");

        Assert.Equal(RoutineParameterDirection.In, function.Parameters[0].Direction);
        Assert.Equal(expected, function.Parameters[1].Direction.Kind);
        Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType);
    }

    [Theory]
    [InlineData(1231U, 1700U)]
    [InlineData(2276U, 2276U)]
    [InlineData(2277U, 2283U)]
    [InlineData(5078U, 5077U)]
    public async Task MapsVariadicParameterElementTypes(uint variadicTypeId, uint expectedElementTypeId)
    {
        (PgDbRows rows, RoutineEntity routine) = await GetRowsAsync("get_late_charge");
        routine.AllParameterTypeIds = [expectedElementTypeId, variadicTypeId];
        routine.ParameterModes = ['i', 'v'];

        PgStoredFunction function = MapFunction(rows, "get_late_charge");

        RoutineParameter.Postgres variadic = function.Parameters[1];
        Assert.Equal(RoutineParameterDirection.Variadic, variadic.Direction);
        Assert.Equal(function.Parameters[0].DataType, variadic.VariadicElementType);
    }

    [Fact]
    public async Task MapsMissingOrEmptyCatalogParameterNamesToUnnamedParameters()
    {
        (PgDbRows rows, RoutineEntity lateCharge) = await GetRowsAsync("get_late_charge");
        lateCharge.ParameterNames = ["", "p_lateness_rate"];
        RoutineEntity similarity = rows.Routines.Single(routine => routine.Name == "title_similarity");
        similarity.ParameterNames = null;

        PgRoutineMappingResult result = Map(rows);

        PgStoredFunction function = result.Functions.Values.Single(item => item.Name.Name == "get_late_charge");
        Assert.Equal([null, "p_lateness_rate"], function.Parameters.Select(parameter => parameter.Name?.Name));
        PgStoredFunction unnamed = result.Functions.Values.Single(item => item.Name.Name == "title_similarity");
        Assert.All(unnamed.Parameters, parameter => Assert.Null(parameter.Name));
    }

    [Fact]
    public async Task MapsSetReturningScalarFunctionToSetOfReturn()
    {
        (PgDbRows rows, RoutineEntity routine) = await GetRowsAsync("get_late_charge");
        routine.ReturnsSet = true;

        PgStoredFunction function = MapFunction(rows, "get_late_charge");

        FunctionReturn.SetOf setOf = Assert.IsType<FunctionReturn.SetOf>(function.ReturnType);
        Assert.IsType<FunctionReturn.DataTypeReturn>(setOf.ReturnType);
    }

    [Theory]
    [InlineData(13U, "$libdir/late_charge", "'$libdir/late_charge', 'late_charge_impl'")]
    [InlineData(12U, null, "'late_charge_impl'")]
    public async Task MapsNonSqlRoutineBodiesToLiteralSource(uint languageId, string? libraryName, string expected)
    {
        (PgDbRows rows, RoutineEntity routine) = await GetRowsAsync("get_late_charge");
        routine.LanguageId = languageId;
        routine.LibraryName = libraryName;
        routine.BodySource = "late_charge_impl";

        PgStoredFunction function = MapFunction(rows, "get_late_charge");

        PgRoutineBody.Literal body = Assert.IsType<PgRoutineBody.Literal>(function.Body);
        Assert.Equal(expected, body.RawLiteral);
        Assert.True(body.UseAsBeforeBody);
    }

    [Theory]
    [InlineData('s', PgRoutineParallel.ValueKind.Safe)]
    [InlineData('r', PgRoutineParallel.ValueKind.Restricted)]
    public async Task MapsParallelSafetyAndSecurityDefinerFunctionOptions(char parallelSafety, PgRoutineParallel.ValueKind expected)
    {
        (PgDbRows rows, RoutineEntity routine) = await GetRowsAsync("get_late_charge");
        routine.ParallelSafety = parallelSafety;
        routine.SecurityDefiner = true;

        PgStoredFunction function = MapFunction(rows, "get_late_charge");

        Assert.Equal(expected, function.Options?.Parallel.Kind);
        Assert.Equal(SecurityContext.Definer, function.Options?.Security);
    }

    [Fact]
    public async Task MapsSecurityDefinerProcedureWithSqlStandardBodyFromDeparsedDefinition()
    {
        (PgDbRows rows, RoutineEntity routine) = await GetRowsAsync("refresh_book_rental_totals");
        routine.LanguageId = 14U;
        routine.BodySource = "";
        routine.SecurityDefiner = true;
        rows = ReplaceDeparsed(rows, routine.RoutineId,
            "CREATE OR REPLACE PROCEDURE library_activity.refresh_book_rental_totals()\n LANGUAGE sql\nBEGIN ATOMIC\n SELECT 1;\nEND\n");

        PgStoredProcedure procedure = Assert.Single(Map(rows).Procedures.Values);

        Assert.IsNotType<PgRoutineBody>(procedure.Body, exactMatch: false);
        Assert.Equal(SecurityContext.Definer, procedure.Options?.Security);
    }

    [Theory]
    [MemberData(nameof(InvalidRoutineRows), DisableDiscoveryEnumeration = true)]
    public async Task RejectsInconsistentRoutineCatalogRows(string routineName, Action<RoutineEntity> mutate,
        string expectedMessage)
    {
        (PgDbRows rows, RoutineEntity routine) = await GetRowsAsync(routineName);
        mutate(routine);

        var exception = Assert.Throws<InvalidOperationException>(() => Map(rows));

        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsDeparsedDefinitionThatIsNotARoutine()
    {
        (PgDbRows rows, RoutineEntity routine) = await GetRowsAsync("get_late_charge");
        routine.BodySource = "";
        rows = ReplaceDeparsed(rows, routine.RoutineId, "SELECT 1");

        var exception = Assert.Throws<InvalidOperationException>(() => Map(rows));

        Assert.Contains("Deparsed definition for routine get_late_charge parsed as", exception.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, Action<RoutineEntity>, string> InvalidRoutineRows => new()
    {
        { "get_late_charge", routine => routine.RoutineKind = 'x', "unsupported catalog kind 'x'" },
        { "get_late_charge", routine => { routine.RoutineKind = 'p'; routine.BodySource = ""; }, "parsed as CreateFunction" },
        { "refresh_book_rental_totals", routine => { routine.RoutineKind = 'f'; routine.BodySource = ""; }, "parsed as CreateProcedure" },
        { "get_late_charge", routine => routine.ParameterModes = ['i'], "mismatched argument types and modes" },
        { "get_late_charge", routine => routine.ParameterDefaultCount = -1, "has defaults but no parsed declaration" },
        {
            "get_late_charge",
            routine =>
            {
                routine.BodySource = "";
                routine.AllParameterTypeIds = [23U, 1700U, 23U];
                routine.ParameterModes = ['i', 'i', 'i'];
            },
            "mismatched catalog and parsed parameter counts"
        },
        { "get_late_charge", routine => routine.ParameterDefaultCount = 1, "1 catalog defaults but 0 parsed defaults" },
        {
            "get_late_charge",
            routine =>
            {
                routine.AllParameterTypeIds = routine.InputParameterTypeIds;
                routine.ParameterModes = ['i', 'x'];
            },
            "unsupported argument mode 'x'"
        },
        { "get_late_charge", routine => routine.ParameterNames = ["p_rental_id"], "fewer parameter names than parameter types" },
        {
            "get_late_charge",
            routine =>
            {
                routine.AllParameterTypeIds = [23U, 2283U];
                routine.ParameterModes = ['i', 'v'];
            },
            "non-array VARIADIC parameter"
        },
        {
            "search_available_books",
            routine => routine.ParameterNames = ["search_term", "", "full_title", "title", "description", "authors", "genres"],
            "unnamed TABLE return column"
        },
        { "get_late_charge", routine => routine.BodySource = "", "has no source body" },
        { "get_late_charge", routine => routine.Volatility = 'x', "unsupported volatility 'x'" },
        { "get_late_charge", routine => routine.ParallelSafety = 'x', "unsupported parallel mode 'x'" },
        { "get_late_charge", routine => routine.Settings = ["search_path"], "has no name/value separator" },
        { "refresh_book_rental_totals", routine => routine.Settings = ["=library_activity"], "has no name/value separator" },
    };

    private async Task<(PgDbRows Rows, RoutineEntity Routine)> GetRowsAsync(string routineName)
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        PgDbRows rows = snapshot.ToRows();
        return (rows, rows.Routines.Single(routine => routine.Name == routineName));
    }

    private PgRoutineMappingResult Map(PgDbRows rows)
    {
        var snapshot = new PgDbSnapshot(rows);
        return new PgRoutineMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();
    }

    private PgStoredFunction MapFunction(PgDbRows rows, string name)
    {
        return Map(rows).Functions.Values.Single(function => function.Name.Name == name);
    }

    private static PgDbRows ReplaceDeparsed(PgDbRows rows, uint routineId, string definition)
    {
        return rows with
        {
            Deparsed = rows.Deparsed with
            {
                Objects =
                [
                    .. rows.Deparsed.Objects.Select(item =>
                        item.ClassId == PgSystemTableIds.Routine && item.ObjectId == routineId
                            ? item with { Definition = definition }
                            : item)
                ]
            }
        };
    }

    private static RoutineEntity Copy(RoutineEntity routine, short defaultCount, bool leakproof, string[] settings)
    {
        return new RoutineEntity
        {
            RoutineId = routine.RoutineId,
            Name = routine.Name,
            SchemaId = routine.SchemaId,
            OwnerId = routine.OwnerId,
            LanguageId = routine.LanguageId,
            EstimatedCost = routine.EstimatedCost,
            EstimatedRows = routine.EstimatedRows,
            VariadicTypeId = routine.VariadicTypeId,
            SupportFunctionId = routine.SupportFunctionId,
            RoutineKind = routine.RoutineKind,
            SecurityDefiner = routine.SecurityDefiner,
            IsLeakproof = leakproof,
            IsStrict = routine.IsStrict,
            ReturnsSet = routine.ReturnsSet,
            Volatility = routine.Volatility,
            ParallelSafety = routine.ParallelSafety,
            ParameterDefaultCount = defaultCount,
            ReturnTypeId = routine.ReturnTypeId,
            InputParameterTypeIds = routine.InputParameterTypeIds,
            AllParameterTypeIds = routine.AllParameterTypeIds,
            ParameterModes = routine.ParameterModes,
            ParameterNames = routine.ParameterNames,
            TransformTypeIds = routine.TransformTypeIds,
            BodySource = routine.BodySource,
            LibraryName = routine.LibraryName,
            Settings = settings
        };
    }
}
