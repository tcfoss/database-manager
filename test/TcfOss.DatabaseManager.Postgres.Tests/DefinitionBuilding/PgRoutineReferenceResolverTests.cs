using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgRoutineReferenceResolverTests : PgDefinitionBuildingTestsBase
{
    [Fact]
    public void Resolve_RoutineKindMatchesAllArgumentsIncludingOutputParameters()
    {
        PgDefinition definition = BuildDefinition("CREATE FUNCTION f(a INT, OUT b TEXT) LANGUAGE sql AS $$ SELECT 'x' $$");
        PgRoutineReferenceResolver resolver = CreateResolver(definition);
        PgRoutineReference reference = ParseReference("f(INT, TEXT)");

        ObjectHandle handle = resolver.Resolve(reference, DroppableObject.Routine, GetSchema(), new SourceRef(0, 0, 1));

        Assert.Equal(Assert.Single(definition.Functions.Keys), handle);
    }

    [Fact]
    public void Resolve_FunctionKindDoesNotMatchAllArgumentsIncludingOutputParameters()
    {
        PgDefinition definition = BuildDefinition("CREATE FUNCTION f(a INT, OUT b TEXT) LANGUAGE sql AS $$ SELECT 'x' $$");
        PgRoutineReferenceResolver resolver = CreateResolver(definition);
        PgRoutineReference reference = ParseReference("f(INT, TEXT)");

        Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(() =>
            resolver.Resolve(reference, DroppableObject.Function, GetSchema(), new SourceRef(0, 0, 1)));
    }

    private static PgRoutineReference ParseReference(string routine)
    {
        var comment = Assert.IsType<CommentOn>(ParseStatement($"COMMENT ON FUNCTION {routine} IS 'x'"));
        var target = Assert.IsType<PgStatementCommentTarget.Routine>(comment.Target);
        return new PgRoutineReference(target.Name, target.Parameters);
    }

    private static PgRoutineReferenceResolver CreateResolver(PgDefinition definition)
    {
        var config = PgTestConfig.GetTestConfig();
        var types = new PgTypeResolutionManager(config, [], [], [], new PgComponentNormalizer(config), new SourceManager());
        return new PgRoutineReferenceResolver(config, definition, types);
    }
}
