using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.DefinitionMapping;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Core.Tests;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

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
        Assert.Equal(function.Body, function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).Body);

        ItemRef dependency = Assert.Single(function.GetReferencedItems(CreateProceduralContext(definition, ObjectNameFilters.AnyObject)));
        AssertReference(dependency, ItemType.Table, "items");
        Assert.Equal("items", dependency.ObjectHandle?.Name);
    }

    [Fact]
    public void ProceduralAssignments_BindLocalTargetsAndExpressionNames()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            DECLARE result INT; item RECORD; items INT[];
            BEGIN
                result := p + 1;
                item.id := result;
                items[result] := $1;
                $1 := result;
            END
            """);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        ItemRef[] references = [.. function.GetReferencedItems(CreateProceduralContext(definition))];

        Assert.Collection(references,
            reference =>
            {
                AssertReference(reference, ItemType.Variable, "result");
                Assert.IsType<ItemRef.LocalTargetRef>(reference);
                Assert.NotNull(reference.LocalBinding);
            },
            reference =>
            {
                AssertReference(reference, ItemType.Parameter, "p");
                Assert.NotNull(reference.LocalBinding);
            },
            reference =>
            {
                AssertReference(reference, ItemType.RecordField, "item.id");
                Assert.IsType<ItemRef.LocalTargetRef>(reference);
                Assert.NotNull(reference.LocalBinding);
            },
            reference =>
            {
                AssertReference(reference, ItemType.Variable, "result");
                Assert.NotNull(reference.LocalBinding);
            },
            reference => AssertReference(Assert.IsType<ItemRef.LocalTargetRef>(reference), ItemType.Variable, "items"),
            reference => AssertReference(reference, ItemType.Variable, "result"),
            reference => AssertReference(reference, ItemType.Parameter, "$1"),
            reference => AssertReference(Assert.IsType<ItemRef.LocalTargetRef>(reference), ItemType.Parameter, "$1"),
            reference => AssertReference(reference, ItemType.Variable, "result"));
        Assert.Same(references[1].LocalBinding, references[7].LocalBinding);
        Assert.Empty(function.GetReferencedItems(
            CreateProceduralContext(definition, ObjectNameFilters.AnyObject)));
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
    public void ProceduralNames_BindSelectIntoAfterOrderByAsALocalTarget()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            DECLARE result INT;
            BEGIN
                SELECT id FROM items ORDER BY id INTO STRICT result;
                RETURN result;
            END
            """);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        ItemRef[] references = [.. function.GetReferencedItems(
            CreateProceduralContext(definition, ObjectNameFilters.Variable))];

        Assert.Collection(references,
            reference => AssertReference(Assert.IsType<ItemRef.LocalTargetRef>(reference), ItemType.Variable, "result"),
            reference => AssertReference(reference, ItemType.Variable, "result"));
        Assert.NotNull(references[0].LocalBinding);
        Assert.Same(references[0].LocalBinding, references[1].LocalBinding);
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
    public void ProceduralNames_RejectDuplicateCursorParametersWithoutLeakingTheScope()
    {
        const string body = "DECLARE c CURSOR (arg INT, ARG TEXT) FOR SELECT arg; BEGIN NULL; END";
        PgDefinition definition = BuildProceduralDefinition(body);
        ReferencedItemsManager context = CreateProceduralContext(definition);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        var exception = Assert.Throws<SqlSyntaxException.DuplicateProceduralName>(
            () => function.GetReferencedItems(context).ToArray());

        int start = body.IndexOf("ARG", StringComparison.Ordinal);
        Assert.Equal(new SourceRef(271, start, start + "ARG".Length), exception.ObjectSourceRef);
        Assert.False(context.HasLocalScope);
        Assert.Null(context.CurrentBindingTime);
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

        ItemRef reference = Assert.Single(Assert.Single(definition.Functions.Values)
            .GetReferencedItems(CreateProceduralContext(definition)));
        var marker = Assert.IsType<ItemRef.UnanalyzedContentRef>(reference);
        Assert.Equal(UnanalyzedContentKind.OpaqueBody, marker.Kind);
        Assert.Equal(ReferenceBindingTime.Execution, marker.BindingTime);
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

    [Fact]
    public void Dependencies_DeclarationsBindAtCreationAndResolveCanonicalTypes()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TYPE mood AS ENUM ('ok');
            CREATE TYPE span AS RANGE (subtype = int4);
            CREATE SEQUENCE counter;
            CREATE TABLE items (id INT DEFAULT nextval('counter'), m mood[]);
            CREATE VIEW v AS SELECT id FROM items;
            CREATE FUNCTION g(x mood, r items) RETURNS span_multirange LANGUAGE sql RETURN NULL;
            """);
        ReferencedItemsManager context = CreateDependencyContext(definition);

        ItemRef[] tableReferences = [.. Assert.Single(definition.Tables.Values).GetReferencedItems(context)];
        ItemRef[] viewReferences = [.. Assert.Single(definition.Views.Values).GetReferencedItems(context)];
        ItemRef[] functionReferences = [.. Assert.Single(definition.Functions.Values).GetReferencedItems(context)];

        Assert.Collection(tableReferences,
            reference => AssertResolved(reference, ItemType.Sequence, "public.counter", "counter"),
            reference => AssertReference(reference, ItemType.Unknown, "NEXTVAL"),
            reference => AssertResolved(reference, ItemType.Type, "public.mood", "mood")); // array element type
        AssertResolved(Assert.IsType<ItemRef.ObjectNameRef>(viewReferences[0]), ItemType.Table, "items", "items");
        Assert.Collection(functionReferences,
            reference => AssertResolved(reference, ItemType.Type, "public.mood", "mood"),
            reference => AssertResolved(reference, ItemType.Table, "public.items", "items"), // row type
            reference => AssertResolved(reference, ItemType.Type, "public.span", "span")); // multirange owner
        Assert.All([.. tableReferences, .. viewReferences, .. functionReferences],
            reference => Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime));
        Assert.Null(context.CurrentBindingTime);
    }

    [Fact]
    public void Dependencies_PoliciesResolveTheirTableAndBindBothExpressionsAtCreation()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TABLE items (id INT);
            CREATE FUNCTION visible(value INT) RETURNS BOOLEAN RETURN value > 0;
            CREATE FUNCTION writable(value INT) RETURNS BOOLEAN RETURN value > 1;
            CREATE POLICY p ON items USING (visible(id)) WITH CHECK (writable(id))
            """);
        ReferencedItemsManager context = CreateDependencyContext(definition, ObjectNameFilters.AnyObject);
        CreatePolicy policy = Assert.IsType<CreatePolicy>(ParseStatement("CREATE POLICY p ON items"));

        AssertResolved(Assert.Single(policy.GetReferencedItems(context)), ItemType.Table, "items", "items");
        ItemRef[] references = [.. definition.Tables.GetEntry("items").GetReferencedItems(context)];
        Assert.Collection(references,
            reference => AssertResolved(reference, ItemType.Function, "visible", "visible"),
            reference => AssertResolved(reference, ItemType.Function, "writable", "writable"));
        Assert.All(references, reference => Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dependencies_PolicyTargetsDoNotBindToViewsOrLocalNames(bool hasDefinition)
    {
        var context = new ReferencedItemsManager
        {
            NameHandling = NameHandling.Postgres,
            ActiveSchema = GetSchema(),
            Definition = hasDefinition ? BuildDefinition("CREATE VIEW items AS SELECT 1 AS id") : null,
            Filters = ObjectNameFilters.AnyObject
        };
        using var scope = context.EnterLocalScope();
        context.AddScopedLocal(new Identifier("items"));
        var policy = Assert.IsType<CreatePolicy>(ParseStatement("CREATE POLICY p ON items"));

        ItemRef reference = Assert.Single(policy.GetReferencedItems(context));

        AssertReference(reference, ItemType.Table, "items");
        Assert.Null(reference.ObjectHandle);
    }

    [Fact]
    public void Dependencies_ProceduralBodiesBindAtExecutionAfterCreationSignature()
    {
        PgDefinition definition = BuildProceduralDefinition("BEGIN PERFORM id FROM items; END");
        ReferencedItemsManager context = CreateDependencyContext(definition, ObjectNameFilters.AnyObject);

        ItemRef reference = Assert.Single(Assert.Single(definition.Functions.Values).GetReferencedItems(context));

        AssertResolved(reference, ItemType.Table, "items", "items");
        Assert.Equal(ReferenceBindingTime.Execution, reference.BindingTime);
        Assert.Null(context.CurrentBindingTime);
    }

    [Fact]
    public void Dependencies_MarkDynamicSqlAlongsideCommandExpressionReferences()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            DECLARE r RECORD;
            BEGIN
                EXECUTE f(p);
                FOR r IN EXECUTE 'SELECT 1' LOOP END LOOP;
                OPEN c FOR EXECUTE 'SELECT 2';
            END
            """);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        ItemRef[] references = [.. function.GetReferencedItems(CreateDependencyContext(definition,
            ObjectNameFilters.AnyObject | ObjectNameFilters.UnanalyzedContent))];

        Assert.Collection(references,
            reference => AssertMarker(reference, UnanalyzedContentKind.DynamicSql), // EXECUTE
            reference => AssertResolved(reference, ItemType.Function, "f", "f"),
            reference => AssertMarker(reference, UnanalyzedContentKind.DynamicSql), // FOR ... EXECUTE
            reference => AssertMarker(reference, UnanalyzedContentKind.DynamicSql)); // OPEN ... FOR EXECUTE
        Assert.All(references, reference => Assert.Equal(ReferenceBindingTime.Execution, reference.BindingTime));
        Assert.DoesNotContain(function.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.AnyObject)),
            reference => reference is ItemRef.UnanalyzedContentRef);
    }

    [Theory]
    [InlineData("sql", ReferenceBindingTime.Creation)]
    [InlineData("plpgsql", ReferenceBindingTime.Execution)]
    public void Dependencies_MarkOpaqueBodiesWithBodyBinding(string language, ReferenceBindingTime expected)
    {
        PgDefinition definition = BuildDefinition($"CREATE FUNCTION f() RETURNS INT LANGUAGE {language} AS 'SELECT 1'");

        ItemRef reference = Assert.Single(Assert.Single(definition.Functions.Values)
            .GetReferencedItems(CreateDependencyContext(definition)));

        AssertMarker(reference, UnanalyzedContentKind.OpaqueBody);
        Assert.Equal(expected, reference.BindingTime);
    }

    [Fact]
    public void Dependencies_ResolveOnlyUniqueVisibleRoutineOverloads()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION app.masked(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION masked(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION ambiguous(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION ambiguous(a TEXT) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE PROCEDURE app.mixed(a TEXT) LANGUAGE plpgsql AS 'opaque';
            CREATE FUNCTION mixed(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION caller() RETURNS INT LANGUAGE sql RETURN masked(1) + ambiguous('1') + mixed('1');
            """);
        SchemaIdentifier app = new("app", GetSchema().Catalog);
        PgStoredFunction caller = definition.Functions.Values.Single(function => function.Name.Name == "caller");

        ItemRef[] references = [.. caller.GetReferencedItems(
            CreateDependencyContext(definition, ObjectNameFilters.AnyObject, [app, GetSchema()]))];

        Assert.Collection(references,
            reference =>
            {
                // app.masked(INT) hides public.masked(INT) on the search path.
                AssertReference(reference, ItemType.Function, "masked");
                Assert.Equal("app", reference.ObjectHandle?.Schema);
                Assert.NotNull(reference.ObjectHandle?.Parameters);
            },
            reference =>
            {
                AssertReference(reference, ItemType.Function, "ambiguous");
                Assert.Null(reference.ObjectHandle);
            },
            reference =>
            {
                AssertReference(reference, ItemType.Function, "mixed");
                Assert.Null(reference.ObjectHandle);
            });
    }

    [Fact]
    public void Dependencies_TriggerResolvesZeroArgumentFunctionOverload()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TABLE items (id INT);
            CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE FUNCTION audit_fn(a INT) RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE TRIGGER audit AFTER INSERT ON items FOR EACH ROW EXECUTE FUNCTION audit_fn();
            """);

        ItemRef[] references = [.. Assert.Single(Assert.Single(definition.Triggers.Values).Values)
            .GetReferencedItems(CreateDependencyContext(definition))];

        Assert.Collection(references,
            reference => AssertResolved(reference, ItemType.Table, "public.items", "items"),
            reference =>
            {
                AssertResolved(reference, ItemType.Function, "public.audit_fn", "audit_fn");
                Assert.Empty(Assert.NotNull(reference.ObjectHandle?.Parameters));
            });
    }

    [Fact]
    public void Dependencies_TypeDeclarationsPreserveSupportOverloadsAndRespectReferenceFilters()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TYPE widget (
                INPUT = read_widget, OUTPUT = write_widget, ELEMENT = template, SUBSCRIPT = widget_subscript);
            CREATE TYPE template (
                INPUT = read_template, OUTPUT = write_template);
            CREATE FUNCTION read_widget(CSTRING) RETURNS widget LANGUAGE C AS 'opaque';
            CREATE FUNCTION read_widget(INT) RETURNS widget LANGUAGE C AS 'opaque';
            CREATE FUNCTION write_widget(widget) RETURNS CSTRING LANGUAGE C AS 'opaque';
            CREATE FUNCTION widget_subscript(INTERNAL) RETURNS INTERNAL LANGUAGE C AS 'opaque';
            CREATE FUNCTION read_template(CSTRING) RETURNS template LANGUAGE C AS 'opaque';
            CREATE FUNCTION write_template(template) RETURNS CSTRING LANGUAGE C AS 'opaque';
            CREATE TYPE span AS RANGE (SUBTYPE = INT, SUBTYPE_DIFF = int4range_subdiff);
            CREATE TYPE widget_span AS RANGE (SUBTYPE = widget);
            CREATE TYPE pair AS (value widget);
            """);
        PgCustomType widget = definition.CustomTypes.Values.Single(type => type.Name.Name == "widget");
        var input = definition.Functions.Values.Single(function =>
            function.Name.Name == "read_widget" && function.Identity.Parameters!.Value[0] == "CSTRING");
        var output = definition.Functions.Values.Single(function => function.Name.Name == "write_widget");
        PgCustomType range = definition.CustomTypes.Values.Single(type => type.Name.Name == "span");
        PgCustomType customRange = definition.CustomTypes.Values.Single(type => type.Name.Name == "widget_span");
        PgCustomType pair = definition.CustomTypes.Values.Single(type => type.Name.Name == "pair");

        ItemRef[] references = [.. widget.GetReferencedItems(CreateDependencyContext(definition))];

        Assert.Collection(references,
            reference => Assert.Equal(input.Identity, reference.ObjectHandle),
            reference => Assert.Equal(output.Identity, reference.ObjectHandle),
            reference => AssertResolved(reference, ItemType.Function, "public.widget_subscript", "widget_subscript"),
            reference => AssertResolved(reference, ItemType.Type, "public.template", "template"));
        Assert.All(references, reference => Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime));
        AssertResolved(Assert.Single(widget.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Type))),
            ItemType.Type, "public.template", "template");
        AssertResolved(Assert.Single(pair.GetReferencedItems(CreateDependencyContext(definition))),
            ItemType.Type, "public.widget", "widget");
        AssertResolved(Assert.Single(customRange.GetReferencedItems(CreateDependencyContext(definition))),
            ItemType.Type, "public.widget", "widget");
        ItemRef builtIn = Assert.Single(range.GetReferencedItems(CreateDependencyContext(definition)));
        AssertReference(builtIn, ItemType.BuiltInFunction, "pg_catalog.int4range_subdiff");
        Assert.Null(builtIn.ObjectHandle);
        Assert.Empty(range.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.AnyObject)));
    }

    [Fact]
    public void Dependencies_RoutineDefaultsAndReturnTypesRetainTheirOwnDependencies()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TYPE mood AS ENUM ('ok');
            CREATE TABLE items (id INT);
            CREATE FUNCTION default_mood() RETURNS mood LANGUAGE sql RETURN 'ok';
            CREATE FUNCTION report(input mood DEFAULT default_mood())
                RETURNS TABLE (status mood, row_value items) LANGUAGE sql AS 'SELECT NULL';
            CREATE FUNCTION rows() RETURNS SETOF items LANGUAGE sql AS 'SELECT * FROM items';
            """);
        PgStoredFunction report = definition.Functions.Values.Single(function => function.Name.Name == "report");
        PgStoredFunction rows = definition.Functions.Values.Single(function => function.Name.Name == "rows");
        ReferencedItemsManager context = CreateDependencyContext(definition, ObjectNameFilters.AnyObject);

        ItemRef[] references = [.. report.GetReferencedItems(context)];

        Assert.Collection(references,
            reference => AssertResolved(reference, ItemType.Type, "public.mood", "mood"),
            reference => AssertResolved(reference, ItemType.Function, "default_mood", "default_mood"),
            reference => AssertResolved(reference, ItemType.Type, "public.mood", "mood"),
            reference => AssertResolved(reference, ItemType.Table, "public.items", "items"));
        Assert.All(references, reference => Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime));
        AssertResolved(Assert.Single(rows.GetReferencedItems(context)), ItemType.Table, "public.items", "items");

        var partialContext = new ReferencedItemsManager
        {
            NameHandling = NameHandling.Postgres,
            Filters = ObjectNameFilters.Type
        };
        ItemRef unresolved = Assert.Single(rows.GetReferencedItems(partialContext));
        AssertReference(unresolved, ItemType.Type, "public.items");
        Assert.Null(unresolved.ObjectHandle);
    }

    [Fact]
    public void Dependencies_RelationReferencesPreserveSequenceAndMaterializedViewKinds()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE SEQUENCE counter;
            CREATE MATERIALIZED VIEW mv AS SELECT 1 AS id;
            """);
        PgStoredFunction consumer = Assert.Single(
            BuildProceduralDefinition("BEGIN PERFORM id FROM mv CROSS JOIN counter; END").Functions.Values);

        ItemRef[] references = [.. consumer.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.AnyObject))];

        Assert.Collection(references,
            reference => AssertResolved(reference, ItemType.View, "mv", "mv"),
            reference => AssertResolved(reference, ItemType.Sequence, "counter", "counter"));
        Assert.All(references, reference => Assert.Equal(ReferenceBindingTime.Execution, reference.BindingTime));
    }

    [Fact]
    public void Dependencies_StoredViewRowTypesReferenceRelationsNotCustomTypes()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE VIEW live_items AS SELECT 1 AS id;
            CREATE MATERIALIZED VIEW cached_items AS SELECT 1 AS id;
            CREATE FUNCTION report() RETURNS RECORD LANGUAGE sql AS 'SELECT NULL';
            """);
        PgView view = Assert.Single(definition.Views.Values);
        PgMaterializedView cachedView = Assert.Single(definition.MaterializedViews.Values);
        var report = Assert.Single(definition.Functions.Values) with
        {
            ReturnType = new FunctionReturn.Table(
            [
                new(new Identifier("live_row"), new PgDataType.Custom(view.Name)),
                new(new Identifier("cached_row"), new PgDataType.Custom(cachedView.Name))
            ])
        };

        ItemRef[] references = [.. report.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.View))];

        Assert.Collection(references,
            reference => AssertResolved(reference, ItemType.View, "public.live_items", "live_items"),
            reference => AssertResolved(reference, ItemType.View, "public.cached_items", "cached_items"));
        Assert.All(references, reference => Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime));
        Assert.Empty(report.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Type)));
    }

    [Fact]
    public void Dependencies_StoredSequenceRowTypesReferenceSequences()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE SEQUENCE counter;
            CREATE FUNCTION report() RETURNS RECORD LANGUAGE sql AS 'SELECT NULL';
            """);
        PgSequence sequence = Assert.Single(definition.Sequences.Values);
        var report = Assert.Single(definition.Functions.Values) with
        {
            ReturnType = new FunctionReturn.DataTypeReturn(new PgDataType.Custom(sequence.Name))
        };

        ItemRef reference = Assert.Single(report.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Sequence)));

        AssertResolved(reference, ItemType.Sequence, "public.counter", "counter");
    }

    [Fact]
    public void Dependencies_PartialDefinitionPreservesUnresolvedSequenceAndTriggerFunctionNames()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE SEQUENCE counter;
            CREATE TABLE items (id INT DEFAULT nextval('counter'));
            CREATE FUNCTION fire() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION fire();
            """);
        PgTable table = Assert.Single(definition.Tables.Values);
        PgTrigger trigger = Assert.Single(Assert.Single(definition.Triggers.Values).Values);
        var partialContext = new ReferencedItemsManager
        {
            NameHandling = NameHandling.Postgres,
            Filters = ObjectNameFilters.Sequence | ObjectNameFilters.Function
        };

        ItemRef sequence = Assert.Single(table.GetReferencedItems(partialContext));
        ItemRef function = Assert.Single(trigger.GetReferencedItems(partialContext));

        AssertReference(sequence, ItemType.Sequence, "public.counter");
        AssertReference(function, ItemType.Function, "public.fire");
        Assert.Null(sequence.ObjectHandle);
        Assert.Null(function.ObjectHandle);
        Assert.Equal(ReferenceBindingTime.Creation, sequence.BindingTime);
        Assert.Equal(ReferenceBindingTime.Creation, function.BindingTime);
    }

    [Fact]
    public void Dependencies_ReportUndeclaredObjectsButNotAmbiguousRoutinesOrKnownBuiltIns()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION overloaded(INT) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION overloaded(TEXT) RETURNS INT LANGUAGE sql RETURN 2;
            CREATE VIEW uses_extension AS SELECT
                extensions.extension_function(1) AS extension_result,
                CAST(NULL AS extensions.extension_type) AS typed_result,
                'value' COLLATE extensions.extension_collation AS collated_result,
                overloaded(NULL) AS ambiguous_result,
                COALESCE(NULL, 1) AS builtin_result;
            """);
        PgView view = Assert.Single(definition.Views.Values);
        SchemaIdentifier schema = view.Name.Schema;
        var resolver = new DependencyResolver(NullLogger.Instance, [schema]);
        ObjectHandle viewHandle = ObjectHandle.Create(view.Name, NameHandling.Postgres);

        Dictionary<ObjectHandle, DbObjectNode> nodeMap = resolver.ConstructNodeMap(
            [view], definition, new PseudoTableSet(schema, []),
            new PgFunctionNameProvider(), PgTestConfig.GetDifferFormatManager(), NameHandling.Postgres);

        DbObjectNode node = nodeMap[viewHandle];
        Assert.Collection(node.ExternalPrerequisites,
            reference => AssertReference(reference, ItemType.Unknown, "extensions.extension_function"),
            reference => AssertReference(reference, ItemType.Type, "extensions.extension_type"),
            reference => AssertReference(reference, ItemType.Collation, "extensions.extension_collation"));
        Assert.All(node.ExternalPrerequisites,
            reference => Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime));
        Assert.Empty(node.Dependencies);
        Assert.Empty(node.HardDependencyHandles);
    }

    [Fact]
    public void Dependencies_ProcedureCallsResolveOnlyProcedureOverloads()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE PROCEDURE app.unique_call(a INT) LANGUAGE plpgsql AS 'opaque';
            CREATE PROCEDURE app.multiple_calls(a INT) LANGUAGE plpgsql AS 'opaque';
            CREATE PROCEDURE app.multiple_calls(a TEXT) LANGUAGE plpgsql AS 'opaque';
            CREATE FUNCTION app.only_function() RETURNS INT LANGUAGE sql RETURN 1;
            CREATE PROCEDURE caller() LANGUAGE sql BEGIN ATOMIC
                CALL app.unique_call(1);
                CALL app.multiple_calls('1');
                CALL app.only_function();
            END;
            """);
        PgStoredProcedure caller = definition.Procedures.Values.Single(procedure => procedure.Name.Name == "caller");
        PgStoredProcedure unique = definition.Procedures.Values.Single(procedure => procedure.Name.Name == "unique_call");

        ItemRef[] references = [.. caller.GetReferencedItems(CreateDependencyContext(definition))];

        Assert.Collection(references,
            reference =>
            {
                AssertReference(reference, ItemType.Procedure, "app.unique_call");
                Assert.Equal(unique.Identity, reference.ObjectHandle);
            },
            reference =>
            {
                AssertReference(reference, ItemType.Procedure, "app.multiple_calls");
                Assert.Null(reference.ObjectHandle);
            },
            reference =>
            {
                // The call to app.only_function does not resolve to a procedure, so it is treated as unknown.
                AssertReference(reference, ItemType.Unknown, "app.only_function");
                Assert.Null(reference.ObjectHandle);
            });
        Assert.All(references, reference => Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime));
    }

    [Fact]
    public void Dependencies_QualifiedCallsUseSearchPathCatalogWithoutAnActiveSchema()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION app.target() RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION caller() RETURNS INT LANGUAGE sql RETURN app.target();
            """);
        PgStoredFunction caller = definition.Functions.Values.Single(function => function.Name.Name == "caller");
        var context = new ReferencedItemsManager
        {
            NameHandling = NameHandling.Postgres,
            Filters = ObjectNameFilters.All,
            Definition = definition,
            SearchPath = [GetSchema()]
        };
        var noSchemaContext = new ReferencedItemsManager
        {
            NameHandling = NameHandling.Postgres,
            Filters = ObjectNameFilters.All,
            Definition = definition,
            SearchPath = []
        };

        AssertResolved(Assert.Single(caller.GetReferencedItems(context)), ItemType.Function, "app.target", "target");
        ItemRef unresolved = Assert.Single(caller.GetReferencedItems(noSchemaContext));
        AssertReference(unresolved, ItemType.Unknown, "app.target");
        Assert.Null(unresolved.ObjectHandle);
    }

    [Fact]
    public void Dependencies_TypeSupportFunctionWithoutSignatureUsesVisibleOverload()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION app.span_diff(INT, INT) RETURNS FLOAT8 IMMUTABLE LANGUAGE C AS 'opaque';
            CREATE TYPE span AS RANGE (SUBTYPE = INT, SUBTYPE_DIFF = app.span_diff);
            """);
        var type = Assert.IsType<PgCustomType.Range>(Assert.Single(definition.CustomTypes.Values));
        Assert.NotNull(type.SubtypeDiff);
        var nameOnly = type with { SubtypeDiff = type.SubtypeDiff with { Parameters = null } };

        ItemRef reference = Assert.Single(nameOnly.GetReferencedItems(CreateDependencyContext(definition)));

        AssertResolved(reference, ItemType.Function, "app.span_diff", "span_diff");
        Assert.Equal(Assert.Single(definition.Functions.Values).Identity, reference.ObjectHandle);
        Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime);
    }

    [Fact]
    public void Dependencies_DefinitionLookupDistinguishesRoutineSignaturesFromRelationNames()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TABLE items (id INT);
            CREATE FUNCTION items(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION items(a TEXT) RETURNS TEXT LANGUAGE sql RETURN a;
            CREATE PROCEDURE refresh(a INT) LANGUAGE plpgsql AS 'opaque';
            """);
        PgStoredProcedure procedure = Assert.Single(definition.Procedures.Values);

        Assert.Equal(ObjectType.Table, definition.GetObjectType([new Identifier("items")], GetSchema(), NameHandling.Postgres));
        Assert.Equal(ObjectType.Procedure, definition.GetObjectType([new Identifier("refresh")], GetSchema(), NameHandling.Postgres));
        Assert.Equal(ObjectType.Procedure, definition.GetObjectType(procedure.Identity));
        Assert.Null(definition.GetObjectType(procedure.Identity with { Parameters = [] }));
        Assert.All(definition.Functions.Values, function => Assert.Equal(ObjectType.Function, definition.GetObjectType(function.Identity)));
    }

    [Fact]
    public void Dependencies_ResolverMatchesRoutineSignaturesAndTypeScope()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TYPE mood AS ENUM ('ok');
            CREATE TABLE items (id INT, m mood);
            CREATE FUNCTION helper(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION caller(x mood) RETURNS INT LANGUAGE sql RETURN helper(1);
            """);
        PgCustomType mood = Assert.Single(definition.CustomTypes.Values);
        PgTable items = Assert.Single(definition.Tables.Values);
        PgStoredFunction helper = definition.Functions.Values.Single(function => function.Name.Name == "helper");
        PgStoredFunction caller = definition.Functions.Values.Single(function => function.Name.Name == "caller");
        var resolver = new DependencyResolver(NullLogger.Instance);
        var manager = new DifferFormatManager
        {
            QuoteStyle = QuoteStyle.Ansi,
            Formatting = new DifferFormattingSettings(),
            AttributeDefaults = new PgAttributeDefaults(),
        };

        Dictionary<ObjectHandle, DbObjectNode> nodeMap = resolver.ConstructNodeMap([caller, helper, items, mood], definition,
            new PseudoTableSet(GetSchema(), []), new PgFunctionNameProvider(), manager, NameHandling.Postgres);

        ObjectHandle moodHandle = ObjectHandle.Create(mood.Name, NameHandling.Postgres, PgNameScopes.Type);
        var itemsHandle = ObjectHandle.Create(items.Name, NameHandling.Postgres);
        Assert.Equal(new[] { caller.Identity, helper.Identity, itemsHandle, moodHandle }.Order(), nodeMap.Keys.Order());
        Assert.Collection(nodeMap[caller.Identity].Dependencies,
            dependency => Assert.Equal((moodHandle, ItemType.Type, DependencyType.Hard),
                (dependency.Handle, dependency.ItemType, dependency.DependencyType)),
            dependency => Assert.Equal((helper.Identity, ItemType.Function, DependencyType.Hard),
                (dependency.Handle, dependency.ItemType, dependency.DependencyType)));
        DependencyNode tableDependency = Assert.Single(nodeMap[itemsHandle].Dependencies);
        Assert.Equal((moodHandle, DependencyType.Hard), (tableDependency.Handle, tableDependency.DependencyType));
        List<ObjectHandle> order = [.. resolver.TopologicalSort(nodeMap).Select(node => node.Handle)];
        Assert.True(order.IndexOf(moodHandle) < order.IndexOf(itemsHandle));
        Assert.True(order.IndexOf(moodHandle) < order.IndexOf(caller.Identity));
        Assert.True(order.IndexOf(helper.Identity) < order.IndexOf(caller.Identity));
    }

    [Fact]
    public void Dependencies_CastTargetsInDeclarationsAndSqlBodiesBindAtCreation()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TABLE items (
                label TEXT DEFAULT CAST('ok' AS mood)::text,
                CONSTRAINT valid_label CHECK (label::mood IS NOT NULL)
            );
            CREATE INDEX item_mood ON items ((CAST(label AS mood)));
            CREATE DOMAIN mood_label AS TEXT CONSTRAINT valid_mood CHECK (VALUE::mood IS NOT NULL);
            CREATE VIEW item_view AS SELECT CAST(NULL AS mood[]) AS labels;
            CREATE FUNCTION caller() RETURNS TEXT RETURN CAST('ok'::mood AS text);
            CREATE TYPE mood AS ENUM ('ok');
            """);
        PgCustomType mood = definition.CustomTypes.Values.Single(type => type.Name.Name == "mood");
        ObjectHandle moodHandle = mood.GetHandle(NameHandling.Postgres);
        PgTable table = Assert.Single(definition.Tables.Values);
        PgCustomType domain = definition.CustomTypes.Values.Single(type => type.Name.Name == "mood_label");
        PgView view = Assert.Single(definition.Views.Values);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);
        ReferencedItemsManager context = CreateDependencyContext(definition, ObjectNameFilters.Type);

        Assert.Equal(3, table.GetReferencedItems(context).Count());
        Assert.All(table.GetReferencedItems(context), AssertCastTarget);
        AssertCastTarget(Assert.Single(domain.GetReferencedItems(context)));
        AssertCastTarget(Assert.Single(view.GetReferencedItems(context)));
        AssertCastTarget(Assert.Single(function.GetReferencedItems(context)));
        Assert.Empty(function.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Function)));

        void AssertCastTarget(ItemRef reference)
        {
            AssertReference(reference, ItemType.Type, "public.mood");
            Assert.Equal(moodHandle, reference.ObjectHandle);
            Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dependencies_CastTargetsUseSearchPathAndCatalogPrecedence(bool catalogAfterPublic)
    {
        var config = PgTestConfig.GetTestConfig([new("public"), new("app")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE public.regclass AS ENUM ('ok');
            CREATE TYPE app."Mood" AS ENUM ('ok');
            CREATE VIEW app.casts AS SELECT
                NULL::regclass AS unqualified,
                CAST(NULL AS regclass) AS unqualified_cast,
                NULL::pg_catalog.regclass AS qualified_catalog,
                NULL::INTEGER AS grammar_type,
                CAST(NULL AS "Mood") AS found_by_path,
                CAST(NULL AS app."_Mood") AS implicit_array;
            """), GetSchema(), 0);
        PgDefinition definition = builder.ToDefinition();
        PgView view = Assert.Single(definition.Views.Values);
        PgCustomType mood = definition.CustomTypes.Values.Single(type => type.Name.Name == "Mood");
        PgCustomType regclass = definition.CustomTypes.Values.Single(type => type.Name.Name == "regclass");
        CatalogIdentifier catalog = view.Name.Schema.Catalog;
        List<SchemaIdentifier> searchPath = catalogAfterPublic
            ? [new("public", catalog), new("pg_catalog", catalog), new("app", catalog)]
            : [new("pg_catalog", catalog), new("public", catalog), new("app", catalog)];
        var resolver = new DependencyResolver(NullLogger.Instance, searchPath);

        Dictionary<ObjectHandle, DbObjectNode> nodes = resolver.ConstructNodeMap([view, mood, regclass], definition,
            new PseudoTableSet(view.Name.Schema, []), new PgFunctionNameProvider(), PgTestConfig.GetDifferFormatManager(),
            NameHandling.Postgres);

        List<DependencyNode> dependencies = nodes[ObjectHandle.Create(view.Name, NameHandling.Postgres)].Dependencies;
        ObjectHandle moodHandle = mood.GetHandle(NameHandling.Postgres);
        ObjectHandle regclassHandle = regclass.GetHandle(NameHandling.Postgres);
        ObjectHandle[] expected = catalogAfterPublic
            ? [regclassHandle, regclassHandle, moodHandle, moodHandle]
            : [moodHandle, moodHandle];
        Assert.Equal(expected, dependencies.Select(dependency => dependency.Handle));
        Assert.All(dependencies, dependency => Assert.Equal(DependencyType.Hard, dependency.DependencyType));
    }

    [Fact]
    public void Dependencies_CastTargetsCheckConfiguredCatalogBeforeActiveSchema()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TYPE regclass AS ENUM ('ok');
            CREATE TYPE mood AS ENUM ('ok');
            CREATE VIEW casts AS SELECT NULL::regclass AS reg, NULL::mood AS current, NULL::other.mood AS elsewhere;
            """);
        PgView view = Assert.Single(definition.Views.Values);
        PgCustomType mood = definition.CustomTypes.Values.Single(type => type.Name.Name == "mood");
        var context = new ReferencedItemsManager
        {
            Definition = definition,
            ActiveSchema = view.Name.Schema,
            SearchPath = [.. PgTestConfig.GetTestConfig().SearchPath
                .Select(schema => new SchemaIdentifier(schema.Name, view.Name.Schema.Catalog))],
            Filters = ObjectNameFilters.Type,
            NameHandling = NameHandling.Postgres
        };

        Assert.Collection(view.GetReferencedItems(context),
            reference => Assert.Equal(mood.GetHandle(NameHandling.Postgres), reference.ObjectHandle),
            reference =>
            {
                AssertReference(reference, ItemType.Type, "other.mood");
                Assert.Null(reference.ObjectHandle);
            });
    }

    [Fact]
    public void Dependencies_CastTargetsInProceduralBodiesBindAtExecutionAndPreserveUnresolvedTypes()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            BEGIN
                SELECT p::items, CAST(p AS extensions.some_type);
                RETURN p;
            END
            """);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);
        ReferencedItemsManager context = CreateDependencyContext(definition,
            ObjectNameFilters.AnyObject | ObjectNameFilters.Parameter);

        Assert.Collection(function.GetReferencedItems(context),
            reference => AssertReference(reference, ItemType.Parameter, "p"),
            reference =>
            {
                AssertResolved(reference, ItemType.Table, "public.items", "items");
                Assert.Equal(ReferenceBindingTime.Execution, reference.BindingTime);
                Assert.Equal(DependencyType.Soft, DependencyResolver.ClassifyDependency(ObjectType.Function, reference));
            },
            reference => AssertReference(reference, ItemType.Parameter, "p"),
            reference =>
            {
                AssertReference(reference, ItemType.Type, "extensions.some_type");
                Assert.Null(reference.ObjectHandle);
                Assert.Equal(ReferenceBindingTime.Execution, reference.BindingTime);
            },
            reference => AssertReference(reference, ItemType.Parameter, "p"));
    }

    [Fact]
    public void Dependencies_ReportUndeclaredRelationsAtExecutionWithoutReportingDeclaredRelationsOutsideGraph()
    {
        PgDefinition definition = BuildProceduralDefinition("""
            BEGIN
                PERFORM id FROM items;
                PERFORM p FROM extensions.source;
                RETURN p;
            END
            """);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);
        SchemaIdentifier schema = function.Name.Schema;
        var resolver = new DependencyResolver(NullLogger.Instance, [schema]);

        Dictionary<ObjectHandle, DbObjectNode> nodes = resolver.ConstructNodeMap(
            [function], definition, new PseudoTableSet(schema, []),
            new PgFunctionNameProvider(), PgTestConfig.GetDifferFormatManager(), NameHandling.Postgres);

        DbObjectNode node = nodes[function.Identity];
        ItemRef prerequisite = Assert.Single(node.ExternalPrerequisites);
        AssertReference(prerequisite, ItemType.Unknown, "extensions.source");
        Assert.Equal(ReferenceBindingTime.Execution, prerequisite.BindingTime);
        Assert.Empty(node.Dependencies);
    }

    [Fact]
    public void Dependencies_DeclaredOverloadsPrecedeNameBasedBuiltInsButNotKeywordOrCatalogCalls()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION abs(x INT) RETURNS INT LANGUAGE sql RETURN x;
            CREATE FUNCTION "coalesce"(x INT, y INT) RETURNS INT LANGUAGE sql RETURN x;
            CREATE VIEW v AS SELECT
                abs(-1) AS declared_abs,
                pg_catalog.abs(-1) AS catalog_abs,
                round(1.5) AS builtin_round,
                COALESCE(NULL, 1) AS keyword_coalesce,
                "coalesce"(1, 2) AS declared_coalesce;
            """);
        PgView view = Assert.Single(definition.Views.Values);
        PgStoredFunction abs = definition.Functions.Values.Single(function => function.Name.Name == "abs");
        PgStoredFunction coalesce = definition.Functions.Values.Single(function => function.Name.Name == "coalesce");
        SchemaIdentifier schema = view.Name.Schema;
        var resolver = new DependencyResolver(NullLogger.Instance, [schema]);

        ItemRef[] references = [.. view.GetReferencedItems(
            CreateDependencyContext(definition, functionNameProvider: new PgFunctionNameProvider()))];
        Dictionary<ObjectHandle, DbObjectNode> nodes = resolver.ConstructNodeMap(
            [view, abs, coalesce], definition, new PseudoTableSet(schema, []),
            new PgFunctionNameProvider(), PgTestConfig.GetDifferFormatManager(), NameHandling.Postgres);

        Assert.Collection(references,
            reference => AssertResolved(reference, ItemType.Function, "ABS", "abs"),
            reference => AssertReference(reference, ItemType.BuiltInFunction, "pg_catalog.abs"),
            reference => AssertReference(reference, ItemType.BuiltInFunction, "ROUND"),
            reference => AssertReference(reference, ItemType.BuiltInFunction, "COALESCE"),
            reference => AssertResolved(reference, ItemType.Function, "coalesce", "coalesce"));
        DbObjectNode node = nodes[ObjectHandle.Create(view.Name, NameHandling.Postgres)];
        Assert.Equal([abs.Identity, coalesce.Identity], node.Dependencies.Select(dependency => dependency.Handle));
        Assert.Empty(node.ExternalPrerequisites);
    }

    [Fact]
    public void Dependencies_RoutineCallsNarrowOverloadsByArityDefaultsVariadicAndNamedArguments()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION arity(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION arity(a INT, b INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION defaulted(a TEXT, b TEXT DEFAULT 'x') RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION defaulted(a TEXT, b TEXT, c TEXT, d TEXT) RETURNS INT LANGUAGE sql RETURN 2;
            CREATE FUNCTION spread(VARIADIC items TEXT[]) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION spread(a TEXT, b TEXT) RETURNS INT LANGUAGE sql RETURN 2;
            CREATE FUNCTION named(a INT, b TEXT DEFAULT 'x') RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION named(a INT, c INT DEFAULT 1) RETURNS INT LANGUAGE sql RETURN 2;
            CREATE FUNCTION gap(a INT, b INT, c INT DEFAULT 0) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION gap(a INT, c INT) RETURNS INT LANGUAGE sql RETURN 2;
            CREATE VIEW v AS SELECT
                arity('1', '2') AS by_count,
                defaulted('1') AS by_default,
                spread('1', '2', '3') AS variadic_expanded,
                spread(VARIADIC ARRAY['1']) AS variadic_marked,
                spread('1', '2') AS variadic_ambiguous,
                named('1', c => '2') AS by_name,
                named(a => '1') AS named_ambiguous,
                gap(a => '1', c => '2') AS by_name_skipping_required;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef[] references = [.. view.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.AnyObject))];

        Assert.Collection(references,
            reference => AssertSignature(reference, "arity", "INT, INT"),
            reference => AssertSignature(reference, "defaulted", "TEXT, TEXT"),
            reference => AssertSignature(reference, "spread", "TEXT[]"),
            reference => AssertSignature(reference, "spread", "TEXT[]"),
            reference => AssertUnresolvedRoutine(reference, "spread"),
            reference => AssertSignature(reference, "named", "INT, INT"),
            reference => AssertUnresolvedRoutine(reference, "named"),
            reference => AssertSignature(reference, "gap", "INT, INT"));
    }

    [Fact]
    public void Dependencies_ProcedureCallsCountOutArguments()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE PROCEDURE app.report(a INT, OUT total INT) LANGUAGE plpgsql AS 'opaque';
            CREATE PROCEDURE app.report(a INT, b INT, c INT) LANGUAGE plpgsql AS 'opaque';
            CREATE PROCEDURE caller() LANGUAGE sql BEGIN ATOMIC
                CALL app.report(1, NULL);
            END;
            """);
        PgStoredProcedure caller = definition.Procedures.Values.Single(procedure => procedure.Name.Name == "caller");
        PgStoredProcedure report = definition.Procedures.Values.Single(procedure =>
            procedure.Name.Name == "report" && procedure.Parameters.Count == 2);

        ItemRef reference = Assert.Single(caller.GetReferencedItems(CreateDependencyContext(definition)));

        AssertReference(reference, ItemType.Procedure, "app.report");
        Assert.Equal(report.Identity, reference.ObjectHandle);
    }

    [Fact]
    public void Dependencies_RoutineCallsResolveExactStaticArgumentTypes()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE DOMAIN app.code AS TEXT;
            CREATE FUNCTION typed(a INT) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION typed(a BIGINT) RETURNS INT LANGUAGE sql RETURN 2;
            CREATE FUNCTION typed(a NUMERIC) RETURNS INT LANGUAGE sql RETURN 3;
            CREATE FUNCTION typed(a BOOLEAN) RETURNS INT LANGUAGE sql RETURN 4;
            CREATE FUNCTION typed(a VARCHAR(10)) RETURNS INT LANGUAGE sql RETURN 5;
            CREATE FUNCTION typed(a app.code) RETURNS INT LANGUAGE sql RETURN 6;
            CREATE VIEW v AS SELECT
                typed(1) AS int_literal,
                typed(-3000000000) AS bigint_literal,
                typed(1.5) AS numeric_literal,
                typed(TRUE) AS boolean_literal,
                typed(CAST(1 AS int8)) AS catalog_cast,
                typed('x'::VARCHAR(3)) AS normalized_cast,
                typed(CAST('x' AS app.code)) AS domain_cast,
                typed('x') AS unknown_literal,
                typed(NULL) AS null_literal,
                typed(1 + 1) AS untyped_expression,
                typed('x'::TEXT) AS no_exact_match;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef[] references = [.. view.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Function))];

        Assert.Collection(references,
            reference => AssertSignature(reference, "typed", "INT"),
            reference => AssertSignature(reference, "typed", "BIGINT"),
            reference => AssertSignature(reference, "typed", "NUMERIC"),
            reference => AssertSignature(reference, "typed", "BOOLEAN"),
            reference => AssertSignature(reference, "typed", "BIGINT"),
            reference => AssertSignature(reference, "typed", "VARCHAR"),
            reference => AssertSignature(reference, "typed", "\"catalog\".\"app\".\"code\""),
            reference => AssertUnresolvedRoutine(reference, "typed"),
            reference => AssertUnresolvedRoutine(reference, "typed"),
            reference => AssertUnresolvedRoutine(reference, "typed"),
            reference => AssertUnresolvedRoutine(reference, "typed"));
    }

    [Fact]
    public void Dependencies_RoutineCallsDoNotBindSoleOverloadWithDifferentStaticSignature()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION only_int(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE VIEW v AS SELECT only_int(TRUE) AS mismatched, only_int('1') AS unknown_type;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef[] references = [.. view.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Function))];

        Assert.Collection(references,
            reference =>
            {
                AssertUnresolvedRoutine(reference, "only_int");
                Assert.False(Assert.IsType<ItemRef.ObjectNameRef>(reference).IsUndeclared);
            },
            reference => AssertSignature(reference, "only_int", "INT"));
    }

    [Fact]
    public void Dependencies_RoutineCallsWithoutCompatibleOverloadsAreBuiltInOrUndeclared()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION abs(x INT, y INT) RETURNS INT LANGUAGE sql RETURN x;
            CREATE FUNCTION local_only(x INT) RETURNS INT LANGUAGE sql RETURN x;
            CREATE VIEW v AS SELECT abs(-1) AS builtin_abs, local_only(1, 2) AS undeclared;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef[] references = [.. view.GetReferencedItems(
            CreateDependencyContext(definition, functionNameProvider: new PgFunctionNameProvider()))];

        Assert.Collection(references,
            reference => AssertReference(reference, ItemType.BuiltInFunction, "ABS"),
            reference =>
            {
                AssertReference(reference, ItemType.Unknown, "local_only");
                Assert.True(Assert.IsType<ItemRef.ObjectNameRef>(reference).IsUndeclared);
            });
    }

    [Fact]
    public void Dependencies_RoutineCallsWithUnnarrowableArgumentsKeepEveryVisibleOverload()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TABLE items (id INT);
            CREATE FUNCTION solo(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION pair(a INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE FUNCTION pair(a TEXT) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE VIEW v AS SELECT
                solo(DISTINCT 1) AS sole_distinct,
                pair(DISTINCT 1) AS distinct_argument,
                pair(1 ORDER BY 1) AS ordered_argument,
                pair(*) AS wildcard_argument,
                pair(items.*) AS row_argument
            FROM items;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef[] references = [.. view.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Function))];

        Assert.Collection(references,
            reference => AssertSignature(reference, "solo", "INT"),
            reference => AssertUnresolvedRoutine(reference, "pair"),
            reference => AssertUnresolvedRoutine(reference, "pair"),
            reference => AssertUnresolvedRoutine(reference, "pair"),
            reference => AssertUnresolvedRoutine(reference, "pair"));
    }

    [Fact]
    public void Dependencies_RoutineCallsRejectIncompatibleNamedAndVariadicArguments()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION spread(VARIADIC items TEXT[]) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION pairwise(a INT, b INT) RETURNS INT LANGUAGE sql RETURN a;
            CREATE VIEW v AS SELECT
                spread(VARIADIC items => ARRAY['a']) AS named_variadic,
                spread(items => ARRAY['a']) AS named_without_marker,
                pairwise(a => '1', b => '2', c => '3') AS too_many_named,
                pairwise(a => '1', a => '2') AS repeated_name,
                pairwise(b => '2') AS missing_required,
                pairwise('1', b => '2') AS mixed;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef[] references = [.. view.GetReferencedItems(CreateDependencyContext(definition))];

        Assert.Collection(references,
            reference => AssertSignature(reference, "spread", "TEXT[]"),
            reference => AssertReference(reference, ItemType.Unknown, "spread"),
            reference => AssertReference(reference, ItemType.Unknown, "pairwise"),
            reference => AssertReference(reference, ItemType.Unknown, "pairwise"),
            reference => AssertReference(reference, ItemType.Unknown, "pairwise"),
            reference => AssertSignature(reference, "pairwise", "INT, INT"));
    }

    [Fact]
    public void Dependencies_RoutineCallsTypeNumericLiteralsNestedArgumentsTypedStringsAndCastTargets()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE DOMAIN app.code AS TEXT;
            CREATE FUNCTION typed(a INT) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION typed(a BIGINT) RETURNS INT LANGUAGE sql RETURN 2;
            CREATE FUNCTION typed(a NUMERIC) RETURNS INT LANGUAGE sql RETURN 3;
            CREATE FUNCTION typed(a DATE) RETURNS INT LANGUAGE sql RETURN 4;
            CREATE FUNCTION typed(a app.code[]) RETURNS INT LANGUAGE sql RETURN 5;
            CREATE VIEW v AS SELECT
                typed((1)) AS nested,
                typed(0x10) AS radix_integer,
                typed(0o17) AS octal_integer,
                typed(0b101) AS binary_integer,
                typed(1e3) AS exponent,
                typed(2147483648) AS just_past_int,
                typed(-2147483648) AS negated_int_minimum,
                typed(9223372036854775808) AS past_bigint,
                typed(-(1)) AS untyped_negation,
                typed(DATE '2026-01-01') AS typed_string,
                typed(CAST(NULL AS app.code[])) AS custom_array_cast,
                typed(CAST(NULL AS missing_type[])) AS unresolved_array_cast,
                typed(CAST(NULL AS pg_catalog.int8)) AS catalog_named_cast,
                typed(CAST(NULL AS pg_catalog.regclass)) AS unmodeled_catalog_cast,
                typed(CAST(NULL AS missing_type)) AS unresolved_named_cast;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef[] references = [.. view.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Function))];

        Assert.Collection(references,
            reference => AssertSignature(reference, "typed", "INT"),
            reference => AssertSignature(reference, "typed", "INT"),
            reference => AssertSignature(reference, "typed", "INT"),
            reference => AssertSignature(reference, "typed", "INT"),
            reference => AssertSignature(reference, "typed", "NUMERIC"),
            reference => AssertSignature(reference, "typed", "BIGINT"),
            reference => AssertSignature(reference, "typed", "INT"),
            reference => AssertSignature(reference, "typed", "NUMERIC"),
            reference => AssertUnresolvedRoutine(reference, "typed"),
            reference => AssertSignature(reference, "typed", "DATE"),
            reference => AssertSignature(reference, "typed", "\"catalog\".\"app\".\"code\"[]"),
            reference => AssertUnresolvedRoutine(reference, "typed"),
            reference => AssertSignature(reference, "typed", "BIGINT"),
            reference => AssertUnresolvedRoutine(reference, "typed"),
            reference => AssertUnresolvedRoutine(reference, "typed"));
    }

    [Fact]
    public void Dependencies_RoutineCallsDoNotNarrowMisplacedManuallyConstructedVariadicArguments()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION pick(VARIADIC items INT[]) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION pick(a BIGINT, b BIGINT) RETURNS INT LANGUAGE sql RETURN 2;
            """);
        ObjectHandle variadicOverload = definition.Functions.Keys.Single(key => key.Parameters is ["INT[]"]);
        var one = new LiteralValue(new Value.Number("1", IsLong: false));

        RoutineCallSelection variadic = Select(definition, new FunctionArgument.Variadic(Unnamed(one)));
        RoutineCallSelection variadicNotLast = Select(definition, new FunctionArgument.Variadic(Unnamed(one)), Unnamed(one));
        RoutineCallSelection nestedVariadic = Select(definition, new FunctionArgument.Variadic(new FunctionArgument.Variadic(Unnamed(one))));

        Assert.Equal([variadicOverload], variadic.Candidates);
        Assert.Equal(2, variadicNotLast.Candidates.Count);
        Assert.Equal(2, nestedVariadic.Candidates.Count);
    }

    [Fact]
    public void Dependencies_RoutineCallsDoNotSelectOverloadsForUntypedManuallyConstructedArguments()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE FUNCTION pick(a INT) RETURNS INT LANGUAGE sql RETURN 1;
            CREATE FUNCTION pick(a BIGINT) RETURNS INT LANGUAGE sql RETURN 2;
            """);
        ObjectHandle intOverload = definition.Functions.Keys.Single(key => key.Parameters is ["INT"]);
        var pseudoTypeCast = new Cast(new LiteralValue(new Value.Null()), new DataTypeReference.PgPseudoType(PgPseudoType.AnyElement));

        RoutineCallSelection integer = Select(definition, Unnamed(new LiteralValue(new Value.Number("1", IsLong: false))));
        RoutineCallSelection longInteger = Select(definition, Unnamed(new LiteralValue(new Value.Number("1", IsLong: true))));
        RoutineCallSelection pseudoType = Select(definition, Unnamed(pseudoTypeCast));

        Assert.Equal(intOverload, integer.Selected);
        Assert.Equal(2, longInteger.Candidates.Count);
        Assert.Null(longInteger.Selected);
        Assert.Equal(2, pseudoType.Candidates.Count);
        Assert.Null(pseudoType.Selected);
    }

    [Theory]
    [MemberData(nameof(CatalogOnlyTypeNames))]
    public void Dependencies_CastTargetsToCatalogOnlyTypesAreBuiltIn(string typeName)
    {
        PgDefinition definition = BuildDefinition($"""
            CREATE VIEW v AS SELECT NULL::pg_catalog."{typeName}" AS value;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        Assert.Empty(view.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Type)));
    }

    [Theory]
    [InlineData("regfoo")]
    [InlineData("_regfoo")]
    [InlineData("pg_node")]
    public void Dependencies_CastTargetsToUnknownCatalogTypesStayUnresolved(string typeName)
    {
        PgDefinition definition = BuildDefinition($"""
            CREATE VIEW v AS SELECT NULL::pg_catalog."{typeName}" AS value;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef reference = Assert.Single(view.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.Type)));

        AssertReference(reference, ItemType.Type, "pg_catalog." + typeName);
        Assert.Null(reference.ObjectHandle);
    }

    [Fact]
    public void Dependencies_CastTargetsToViewRowTypesResolveTheirRelations()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE TABLE items (id INT);
            CREATE VIEW item_view AS SELECT id FROM items;
            CREATE MATERIALIZED VIEW item_snapshot AS SELECT id FROM items;
            CREATE VIEW casts AS SELECT NULL::item_view AS ordinary, NULL::item_snapshot AS materialized;
            """);
        PgView view = definition.Views.Values.Single(candidate => candidate.Name.Name == "casts");

        Assert.Collection(view.GetReferencedItems(CreateDependencyContext(definition, ObjectNameFilters.AnyObject)),
            reference => AssertResolved(reference, ItemType.View, "public.item_view", "item_view"),
            reference => AssertResolved(reference, ItemType.View, "public.item_snapshot", "item_snapshot"));
    }

    [Fact]
    public void ResolveType_IgnoresTypeIdentitiesWhoseCustomTypeIsNotDeclared()
    {
        var definition = new PgDefinition
        {
            TypeIdentities = new DatabaseObjectDict<PgTypeIdentity>(NameHandling.Postgres)
            {
                {
                    new ObjectHandle("catalog", "public", "dangling", PgNameScopes.Type),
                    new PgTypeIdentity(ObjectIdentifier.FromStrings("catalog", "public", "dangling"),
                        new PgDataType.Custom(ObjectIdentifier.FromStrings("catalog", "public", "missing")))
                }
            }
        };

        IHaveObjects objects = definition;

        Assert.Null(objects.ResolveType(new ObjectName(new Identifier("dangling")), [new ObjectHandle("catalog", "public", "dangling")],
            NameHandling.Postgres));
    }

    public static TheoryData<string> CatalogOnlyTypeNames()
    {
        string[] names =
        [
            "char", "name", "int2vector", "oidvector", "tid", "xid", "xid8", "cid", "aclitem", "refcursor", "regproc",
            "regprocedure", "regoper", "regoperator", "regclass", "regcollation", "regtype", "regrole", "regnamespace",
            "regconfig", "regdictionary", "gtsvector"
        ];
        return
        [
            "pg_node_tree", "pg_ndistinct", "pg_dependencies", "pg_mcv_list", "pg_brin_bloom_summary",
            "pg_brin_minmax_multi_summary", .. names, .. names.Select(name => "_" + name)
        ];
    }

    private static FunctionArgument.Unnamed Unnamed(Expression expression)
    {
        return new FunctionArgument.Unnamed(new FunctionArgumentExpression.FunctionExpression(expression));
    }

    private static RoutineCallSelection Select(PgDefinition definition, params FunctionArgument[] arguments)
    {
        IHaveObjects objects = definition;
        return objects.SelectRoutineCallCandidates([.. definition.Functions.Keys], new FunctionArguments.List([.. arguments]),
            procedureCall: false, CreateDependencyContext(definition));
    }

    private static void AssertSignature(ItemRef reference, string expectedName, string expectedSignature)
    {
        AssertReference(reference, ItemType.Function, expectedName);
        Assert.Equal(expectedSignature, string.Join(", ", Assert.NotNull(reference.ObjectHandle?.Parameters)));
    }

    private static void AssertUnresolvedRoutine(ItemRef reference, string expectedName)
    {
        AssertReference(reference, ItemType.Function, expectedName);
        Assert.Null(reference.ObjectHandle);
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

    private static void AssertResolved(ItemRef reference, ItemType expectedType, string expectedName, string handleName)
    {
        AssertReference(reference, expectedType, expectedName);
        Assert.Equal(handleName, reference.ObjectHandle?.Name);
    }

    private static void AssertMarker(ItemRef reference, UnanalyzedContentKind expectedKind)
    {
        var marker = Assert.IsType<ItemRef.UnanalyzedContentRef>(reference);
        Assert.Equal(expectedKind, marker.Kind);
        Assert.Empty(marker.Identifiers);
    }

    private static PgDefinition BuildDefinition(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);
        return builder.ToDefinition();
    }

    private static ReferencedItemsManager CreateDependencyContext(PgDefinition definition,
        ObjectNameFilters filters = ObjectNameFilters.All, IReadOnlyList<SchemaIdentifier>? searchPath = null,
        IFunctionNameProvider? functionNameProvider = null)
    {
        return new ReferencedItemsManager
        {
            NameHandling = NameHandling.Postgres,
            ActiveSchema = GetSchema(),
            Definition = definition,
            FunctionNameProvider = functionNameProvider,
            SearchPath = searchPath ?? [GetSchema()],
            Filters = filters
        };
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
