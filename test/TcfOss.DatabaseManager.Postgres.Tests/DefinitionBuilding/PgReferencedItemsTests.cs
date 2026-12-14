using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Tests;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgReferencedItemsTests : PgDefinitionBuildingTestsBase
{
    [Fact]
    public void ProceduralNames_BindParametersLocalsFieldsAndSelectIntoWithoutInventingDependencies()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            DECLARE items RECORD; result INT;
            BEGIN
                SELECT t.id, p, items.id INTO result, items.id, p FROM items t;
                RETURN $1;
            END
            """);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);
        ReferencedItemsManager context = CreateProceduralContext(definition);

        ItemRef[] references = [.. function.GetReferencedItems(context)];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.Table, "items"), // FROM items t
            reference => AssertReference(reference, ItemType.TableColumn, "t.id"),
            reference => AssertReference(reference, ItemType.Parameter, "p"), // SELECT expression
            reference => AssertReference(reference, ItemType.RecordField, "items.id"), // SELECT expression
            reference => AssertReference(reference, ItemType.Variable, "result"),
            reference => AssertReference(reference, ItemType.RecordField, "items.id"), // INTO target
            reference => AssertReference(reference, ItemType.Parameter, "p"), // INTO target
            reference => AssertReference(reference, ItemType.Parameter, "$1"));
        Assert.All(references.Skip(2), reference =>
        {
            Assert.NotNull(reference.LocalBinding);
            Assert.Null(reference.ObjectHandle);
            Assert.Null(reference.ColumnIdentifier);
        });
        Assert.Same(references[3].LocalBinding, references[5].LocalBinding);
        Assert.Same(references[2].LocalBinding, references[6].LocalBinding);
        Assert.Same(references[2].LocalBinding, references[7].LocalBinding);
        Assert.All(references[4..7], reference => Assert.IsType<ItemRef.LocalTargetRef>(reference));
        Assert.Equal("items", references[0].ObjectHandle?.Name);
        Assert.Equal("id", references[1].ColumnIdentifier?.Name);
        Assert.False(context.HasLocalScope);
        Assert.Equal(function.Body, function.ToCreateStatement(true).Body);

        ItemRef dependency = Assert.Single(function.GetReferencedItems(CreateProceduralContext(definition, ObjectNameFilters.AnyObject)));
        AssertReference(dependency, ItemType.Table, "items");
        Assert.Equal("items", dependency.ObjectHandle?.Name);
    }

    [Fact]
    public void SqlStandardReturnBodies_BindRoutineParameters()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            "CREATE FUNCTION f(p INT) RETURNS INT RETURN p"), GetSchema(), 0);
        PgDefinition definition = builder.ToDefinition();
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        ItemRef reference = Assert.Single(function.GetReferencedItems(CreateProceduralContext(definition)));

        AssertReference(reference, ItemType.Parameter, "p");
    }

    [Fact]
    public void SqlStandardReturnBodies_BindOutputParameters()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            "CREATE FUNCTION f(OUT result INT) RETURNS INT RETURN result"), GetSchema(), 0);
        PgDefinition definition = builder.ToDefinition();
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        ItemRef reference = Assert.Single(function.GetReferencedItems(CreateProceduralContext(definition)));

        AssertReference(reference, ItemType.Parameter, "result");
    }

    [Fact]
    public void ProceduralNames_ResolveDeclarationInitializersAndRestoreShadowedParameters()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            BEGIN
                DECLARE p INT DEFAULT p; copied INT DEFAULT p; forward_ref INT DEFAULT later; later INT;
                BEGIN
                    SELECT p, f.p, copied, later;
                END;
                SELECT p;
            END
            """);

        ItemRef[] references = [.. Assert.Single(definition.Functions.Values)
            .GetReferencedItems(CreateProceduralContext(definition))];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.Parameter, "p"), // DEFAULT for p, before shadowing
            reference => AssertReference(reference, ItemType.Variable, "p"), // DEFAULT for copied
            reference => AssertReference(reference, ItemType.Unknown, "later"), // DEFAULT for forward_ref
            reference => AssertReference(reference, ItemType.Variable, "p"), // Inner SELECT
            reference => AssertReference(reference, ItemType.Parameter, "f.p"),
            reference => AssertReference(reference, ItemType.Variable, "copied"),
            reference => AssertReference(reference, ItemType.Variable, "later"), // Inner SELECT, after declaration
            reference => AssertReference(reference, ItemType.Parameter, "p")); // Outer SELECT
        Assert.Same(references[0].LocalBinding, references[4].LocalBinding);
        Assert.Same(references[0].LocalBinding, references[^1].LocalBinding);
        Assert.Same(references[1].LocalBinding, references[3].LocalBinding);
        Assert.NotSame(references[0].LocalBinding, references[1].LocalBinding);
    }

    [Fact]
    public void ProceduralNames_RespectLabelsQuotedNamesAndStoredIdentifierLength()
    {
        string longName = new('x', 64);
        PgDefinition definition = BuildProceduralDefinition($"""
            <<outer_block>> DECLARE Value INT; "Value" RECORD; {longName} INT;
            BEGIN
                DECLARE value RECORD;
                BEGIN
                    SELECT VALUE.field, outer_block.value, outer_block."Value".field,
                        "Value".field, {longName[..63]};
                END;
                SELECT value, "VALUE";
            END outer_block
            """);

        ItemRef[] references = [.. Assert.Single(definition.Functions.Values)
            .GetReferencedItems(CreateProceduralContext(definition))];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.RecordField, "VALUE.field"),
            reference => AssertReference(reference, ItemType.Variable, "outer_block.value"),
            reference => AssertReference(reference, ItemType.RecordField, "outer_block.Value.field"),
            reference => AssertReference(reference, ItemType.RecordField, "Value.field"),
            reference => AssertReference(reference, ItemType.Variable, longName[..63]),
            reference => AssertReference(reference, ItemType.Variable, "value"),
            reference => AssertReference(reference, ItemType.Unknown, "VALUE"));
        Assert.Same(references[1].LocalBinding, references[5].LocalBinding);
        Assert.Same(references[2].LocalBinding, references[3].LocalBinding);
        Assert.NotSame(references[0].LocalBinding, references[1].LocalBinding);
    }

    [Fact]
    public void ProceduralNames_RangeAndCursorLoopsIntroducePrivateLocalsOnlyInTheBody()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            DECLARE c CURSOR (arg INT) FOR SELECT arg; row_value INT;
            BEGIN
                <<counter>> FOR p IN p .. f.p BY p LOOP
                    SELECT p, counter.p, f.p;
                END LOOP counter;
                FOR row_value IN c(p) LOOP SELECT row_value.field; END LOOP;
                SELECT p, row_value, arg;
            END
            """);

        ItemRef[] references = [.. Assert.Single(definition.Functions.Values)
            .GetReferencedItems(CreateProceduralContext(definition))];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.Parameter, "arg"), // Cursor declaration query
            reference => AssertReference(reference, ItemType.Parameter, "p"), // Range lower bound
            reference => AssertReference(reference, ItemType.Parameter, "f.p"), // Range upper bound
            reference => AssertReference(reference, ItemType.Parameter, "p"), // Range step
            reference => AssertReference(reference, ItemType.Variable, "p"), // Range loop target
            reference => AssertReference(reference, ItemType.Variable, "p"), // Range loop body
            reference => AssertReference(reference, ItemType.Variable, "counter.p"),
            reference => AssertReference(reference, ItemType.Parameter, "f.p"), // Range loop body
            reference => AssertReference(reference, ItemType.Parameter, "p"), // Cursor argument
            reference => AssertReference(reference, ItemType.Variable, "row_value"), // Cursor loop target
            reference => AssertReference(reference, ItemType.RecordField, "row_value.field"),
            reference => AssertReference(reference, ItemType.Parameter, "p"), // SELECT after both loops
            reference => AssertReference(reference, ItemType.Variable, "row_value"), // SELECT after both loops
            reference => AssertReference(reference, ItemType.Unknown, "arg")); // SELECT outside cursor query
        Assert.Same(references[4].LocalBinding, references[5].LocalBinding);
        Assert.Same(references[5].LocalBinding, references[6].LocalBinding);
        Assert.Same(references[1].LocalBinding, references[7].LocalBinding);
        Assert.Same(references[1].LocalBinding, references[11].LocalBinding);
        Assert.NotSame(references[9].LocalBinding, references[12].LocalBinding);
    }

    [Fact]
    public void ProceduralNames_QueryAndForeachTargetsUseExistingLocals()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            DECLARE row_value RECORD; item INT;
            BEGIN
                FOR row_value IN SELECT t.id FROM items t LOOP SELECT row_value.id; END LOOP;
                FOREACH item IN ARRAY ARRAY[p] LOOP SELECT item; END LOOP;
                SELECT row_value.id, item;
                SELECT 1 INTO missing;
            END
            """);

        ItemRef[] references = [.. Assert.Single(definition.Functions.Values)
            .GetReferencedItems(CreateProceduralContext(definition))];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.Table, "items"),
            reference => AssertReference(reference, ItemType.TableColumn, "t.id"),
            reference => AssertReference(reference, ItemType.Variable, "row_value"),
            reference => AssertReference(reference, ItemType.RecordField, "row_value.id"), // Query loop body
            reference => AssertReference(reference, ItemType.Parameter, "p"),
            reference => AssertReference(reference, ItemType.Variable, "item"), // FOREACH target
            reference => AssertReference(reference, ItemType.Variable, "item"), // FOREACH body
            reference => AssertReference(reference, ItemType.RecordField, "row_value.id"), // SELECT after both loops
            reference => AssertReference(reference, ItemType.Variable, "item"), // SELECT after both loops
            reference => AssertReference(reference, ItemType.Unknown, "missing"));
        Assert.Same(references[2].LocalBinding, references[3].LocalBinding);
        Assert.Same(references[2].LocalBinding, references[7].LocalBinding);
        Assert.Same(references[5].LocalBinding, references[6].LocalBinding);
        Assert.Same(references[5].LocalBinding, references[8].LocalBinding);
        Assert.Null(references[^1].ObjectHandle);
    }

    [Fact]
    public void ProceduralNames_ProceduresAndCursorParametersKeepTheirOwnScopes()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            DECLARE c CURSOR (p INT) FOR SELECT p, f.p;
            BEGIN SELECT p, $1; END
            """, procedure: true);

        ItemRef[] references = [.. Assert.Single(definition.Procedures.Values)
            .GetReferencedItems(CreateProceduralContext(definition))];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.Parameter, "p"), // Cursor query
            reference => AssertReference(reference, ItemType.Parameter, "f.p"),
            reference => AssertReference(reference, ItemType.Parameter, "p"), // Procedure body
            reference => AssertReference(reference, ItemType.Parameter, "$1"));
        Assert.NotSame(references[0].LocalBinding, references[1].LocalBinding);
        Assert.Same(references[1].LocalBinding, references[2].LocalBinding);
    }

    [Fact]
    public void ProceduralNames_RestoreCallerScopesOnCompletionAndEarlyDisposal()
    {
        PgDefinition definition = BuildProceduralDefinition("DECLARE local_value INT; BEGIN SELECT p, local_value, caller; END");
        PgStoredFunction function = Assert.Single(definition.Functions.Values);
        ReferencedItemsManager context = CreateProceduralContext(definition);
        PseudoTableSet? originalTables = context.PseudoTables;
        using ReferencedItemsManager.LocalScope callerScope = context.EnterLocalScope();
        context.AddScopedLocal(new Identifier("caller"));
        using ReferencedItemsManager.ContextScope callerContext = context.Enter(ReferencedItemsContext.WhereClause);

        AssertReference(function.GetReferencedItems(context).First(), ItemType.Parameter, "p");
        Assert.Same(originalTables, context.PseudoTables);
        Assert.Equal(ReferencedItemsContext.WhereClause, context.CurrentContext);
        Assert.Null(context.CreateItemRef(new SingleIdentifier(new Identifier("local_value")))!.LocalBinding);
        Assert.Equal(ItemType.Variable, context.CreateItemRef(new SingleIdentifier(new Identifier("caller")))!.Type);
        Assert.Collection(function.GetReferencedItems(context),
            reference => AssertReference(reference, ItemType.Parameter, "p"),
            reference => AssertReference(reference, ItemType.Variable, "local_value"),
            reference => AssertReference(reference, ItemType.Variable, "caller"));
        Assert.Same(originalTables, context.PseudoTables);
        Assert.Null(context.CreateItemRef(new SingleIdentifier(new Identifier("p")))!.LocalBinding);
    }

    [Theory]
    [InlineData(ObjectNameFilters.Parameter, ItemType.Parameter, "p")]
    [InlineData(ObjectNameFilters.Variable, ItemType.Variable, "r")]
    [InlineData(ObjectNameFilters.RecordField, ItemType.RecordField, "r.id")]
    public void ProceduralNames_RespectLocalReferenceFilters(ObjectNameFilters filter, ItemType expectedType, string expectedName)
    {
        PgDefinition definition = BuildProceduralDefinition("DECLARE r RECORD; BEGIN SELECT p, r, r.id; END");

        ItemRef reference = Assert.Single(Assert.Single(definition.Functions.Values)
            .GetReferencedItems(CreateProceduralContext(definition, filter)));

        AssertReference(reference, expectedType, expectedName);
        Assert.Null(reference.ObjectHandle);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("ID")]
    [InlineData("\"id\"")]
    public void ProceduralNames_RejectAmbiguousColumnReferencesAndRestoreScopes(string name)
    {
        PgDefinition definition = BuildProceduralDefinition($"DECLARE id INT; BEGIN SELECT {name} FROM items; END");
        ReferencedItemsManager context = CreateProceduralContext(definition);
        PseudoTableSet? originalTables = context.PseudoTables;

        var error = Assert.Throws<SqlSyntaxException.AmbiguousProceduralName>(() =>
            Assert.Single(definition.Functions.Values).GetReferencedItems(context).ToArray());

        Assert.Equal(271, error.ObjectSourceRef?.SourceId);
        Assert.False(context.HasLocalScope);
        Assert.Same(originalTables, context.PseudoTables);
    }

    [Fact]
    public void ProceduralNames_DistinguishUnquotedParametersFromQuotedColumns()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            BEGIN SELECT P, "P", T.ID FROM items t; END
            """);

        ItemRef[] references = [.. Assert.Single(definition.Functions.Values)
            .GetReferencedItems(CreateProceduralContext(definition))];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.Table, "items"),
            reference => AssertReference(reference, ItemType.Parameter, "P"), // Unquoted P
            reference => AssertReference(reference, ItemType.TableColumn, "P"), // Quoted "P"
            reference => AssertReference(reference, ItemType.TableColumn, "T.ID"));
        Assert.Equal("P", references[2].ColumnIdentifier?.Name);
        Assert.Equal("id", references[3].ColumnIdentifier?.Name);
    }

    [Fact]
    public void ProceduralNames_PerformQueryScopesDoNotLeakIntoFollowingStatements()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            BEGIN PERFORM t.id, p FROM items t; PERFORM t.id, p; END
            """);
        ReferencedItemsManager context = CreateProceduralContext(definition);
        PseudoTableSet? originalTables = context.PseudoTables;

        ItemRef[] references = [.. Assert.Single(definition.Functions.Values).GetReferencedItems(context)];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.Table, "items"),
            reference => AssertReference(reference, ItemType.TableColumn, "t.id"), // First PERFORM, with FROM
            reference => AssertReference(reference, ItemType.Parameter, "p"), // First PERFORM
            reference => AssertReference(reference, ItemType.Unknown, "t.id"), // Second PERFORM, without FROM
            reference => AssertReference(reference, ItemType.Parameter, "p")); // Second PERFORM
        Assert.Same(originalTables, context.PseudoTables);
    }

    [Fact]
    public void ProceduralNames_BindTriggerVariablesWithoutAnAttachedTrigger()
    {
        PgDefinition definition = BuildTriggerFunctionDefinition(attachToTables: false);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        ItemRef[] references = [.. function.GetReferencedItems(CreateProceduralContext(definition))];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.RecordField, "NEW.id"),
            reference => AssertReference(reference, ItemType.RecordField, "OLD.label"),
            reference => AssertReference(reference, ItemType.Variable, "TG_OP"),
            reference => AssertReference(reference, ItemType.Variable, "NEW"),
            reference => AssertReference(reference, ItemType.Variable, "OLD"),
            reference => AssertReference(reference, ItemType.Variable, "NEW"));
        Assert.All(references, reference =>
        {
            Assert.NotNull(reference.LocalBinding);
            Assert.Null(reference.ObjectHandle);
            Assert.Null(reference.ColumnIdentifier);
        });
        Assert.Empty(function.GetReferencedItems(CreateProceduralContext(definition, ObjectNameFilters.AnyObject)));
    }

    [Fact]
    public void ProceduralNames_DoNotBindTriggerVariablesForOrdinaryFunctions()
    {
        PgDefinition definition = BuildProceduralDefinition("BEGIN SELECT NEW.id, OLD.label, TG_OP; END");

        Assert.Collection(Assert.Single(definition.Functions.Values)
                .GetReferencedItems(CreateProceduralContext(definition)),
            reference => AssertReference(reference, ItemType.Unknown, "NEW.id"),
            reference => AssertReference(reference, ItemType.Unknown, "OLD.label"),
            reference => AssertReference(reference, ItemType.Unknown, "TG_OP"));
    }

    [Fact]
    public void ProceduralNames_KeepTriggerRecordsGenericWhenFunctionIsSharedAcrossTables()
    {
        PgDefinition definition = BuildTriggerFunctionDefinition(attachToTables: true);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        Assert.Equal(2, definition.Triggers.Count);
        Assert.Collection(function.GetReferencedItems(CreateProceduralContext(definition)),
            reference => AssertReference(reference, ItemType.RecordField, "NEW.id"),
            reference => AssertReference(reference, ItemType.RecordField, "OLD.label"),
            reference => AssertReference(reference, ItemType.Variable, "TG_OP"),
            reference => AssertReference(reference, ItemType.Variable, "NEW"),
            reference => AssertReference(reference, ItemType.Variable, "OLD"),
            reference => AssertReference(reference, ItemType.Variable, "NEW"));
    }

    [Fact]
    public void ProceduralNames_LeaveQuotedBodiesOpaque()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f(p INT) RETURNS INT LANGUAGE plpgsql
            AS $$DECLARE id INT; BEGIN SELECT id INTO p FROM missing; RETURN p; END$$
            """), GetSchema(), 0);
        PgDefinition definition = builder.ToDefinition();

        Assert.Empty(Assert.Single(definition.Functions.Values).GetReferencedItems(CreateProceduralContext(definition)));
    }

    [Theory]
    [InlineData(true, ItemType.Unknown)]
    [InlineData(false, ItemType.Variable)]
    public void ProceduralNames_BlockScopePolicyIsIndependentOfRoutineParameterScope(
        bool blockScopedVariables, ItemType afterBlock)
    {
        PgDefinition definition = BuildProceduralDefinition("""
            BEGIN
                DECLARE nested_value INT; BEGIN SELECT nested_value; END;
                SELECT nested_value, p;
            END
            """);
        ReferencedItemsManager context = CreateProceduralContext(definition, blockScopedVariables: blockScopedVariables);

        ItemRef[] references = [.. Assert.Single(definition.Functions.Values).GetReferencedItems(context)];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.Variable, "nested_value"), // Inside declaring block
            reference => AssertReference(reference, afterBlock, "nested_value"), // After declaring block
            reference => AssertReference(reference, ItemType.Parameter, "p"));
        Assert.False(context.HasLocalScope);
    }

    private static void AssertReference(ItemRef reference, ItemType expectedType, string expectedName)
    {
        Assert.Equal(expectedType, reference.Type);
        Assert.Equal(expectedName, reference.N());
    }

    private static PgDefinition BuildProceduralDefinition(string body, bool procedure = false)
    {
        string header = procedure ? "PROCEDURE f(p INT)" : "FUNCTION f(p INT) RETURNS INT";
        var declaration = Assert.IsType<Statement>(ParseStatement($"CREATE {header} LANGUAGE plpgsql AS 'opaque'"), exactMatch: false);
        var structuredBody = Assert.IsType<Statement>(ParseStatement(body, sourceId: 271), exactMatch: false);
        declaration = declaration switch
        {
            CreateFunction function => function with { Body = structuredBody },
            CreateProcedure storedProcedure => storedProcedure with { Body = structuredBody },
            _ => throw new InvalidOperationException()
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([declaration, .. ParseStatements("""CREATE TABLE items (id INT, "P" INT)""")], GetSchema(), 0);
        return builder.ToDefinition();
    }

    private static PgDefinition BuildTriggerFunctionDefinition(bool attachToTables)
    {
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'"));
        Statement body = Assert.IsType<BeginEnd>(ParseStatement("""
            BEGIN
                SELECT NEW.id, OLD.label, TG_OP, NEW, OLD;
                RETURN NEW;
            END
            """, sourceId: 272));
        function = function with { Body = body };

        List<Statement> statements = [function];
        if (attachToTables)
        {
            statements.Insert(0, Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE new_rows (id INT)")));
            statements.Insert(1, Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE old_rows (label TEXT)")));
            statements.Add(Assert.IsType<CreateTrigger>(ParseStatement(
                "CREATE TRIGGER new_rows_audit AFTER UPDATE ON new_rows FOR EACH ROW EXECUTE FUNCTION audit_fn()")));
            statements.Add(Assert.IsType<CreateTrigger>(ParseStatement(
                "CREATE TRIGGER old_rows_audit AFTER UPDATE ON old_rows FOR EACH ROW EXECUTE FUNCTION audit_fn()")));
        }
        var builder = CreateBuilder();
        builder.ProcessStatements(statements, GetSchema(), 0);
        return builder.ToDefinition();
    }

    private static ReferencedItemsManager CreateProceduralContext(PgDefinition definition,
        ObjectNameFilters filters = ObjectNameFilters.All, bool blockScopedVariables = true)
    {
        return new ReferencedItemsManager
        {
            NameHandling = NameHandling.Postgres,
            BlockScopedVariables = blockScopedVariables,
            ActiveSchema = GetSchema(),
            Filters = filters,
            PseudoTables = new PseudoTableSet(GetSchema(), definition.Tables.Values.Select(table =>
                new PseudoTable(table.Name.Name, table.Name, [.. table.Columns.Select(column => column.Name.Name)],
                    PseudoTableType.Table)))
        };
    }
}
