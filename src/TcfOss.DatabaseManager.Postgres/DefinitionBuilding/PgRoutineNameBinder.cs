using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal static class PgRoutineNameBinder
{
    public static IEnumerable<ItemRef> GetReferencedItems(ObjectIdentifier name,
        IReadOnlyList<RoutineParameter.Postgres> parameters, FunctionReturn? returnType, Statement body,
        Identifier? language, ReferencedItemsManager context, bool isTriggerFunction = false)
    {
        using (context.EnterBindingScope(ReferenceBindingTime.Creation))
        {
            foreach (RoutineParameter.Postgres parameter in parameters)
            {
                foreach (ItemRef item in PgObjectReferences.GetTypeReferences(parameter.DataType, context))
                {
                    yield return item;
                }
                if (parameter.DefaultExpression is { } defaultExpression)
                {
                    foreach (ItemRef item in defaultExpression.GetReferencedItems(context))
                    {
                        yield return item;
                    }
                }
            }
            if (returnType != null)
            {
                foreach (ItemRef item in PgObjectReferences.GetTypeReferences(returnType, context))
                {
                    yield return item;
                }
            }
        }

        // PL/pgSQL resolves names when statements execute. SQL bodies are validated when the routine is created.
        using ReferencedItemsManager.BindingScope binding = context.EnterBindingScope(IsPlpgsql(language)
            ? ReferenceBindingTime.Execution
            : ReferenceBindingTime.Creation);

        if (body is RoutineBodyLiteral or PgRoutineBody.Literal)
        {
            foreach (ItemRef item in body.GetReferencedItems(context))
            {
                yield return item;
            }
            yield break;
        }

        using ReferencedItemsManager.LocalScope scope = context.EnterLocalScope(name.ToSimpleIdentifier());
        int ordinal = 0;
        foreach (RoutineParameter.Postgres parameter in parameters)
        {
            ordinal++;
            context.AddScopedParameter(parameter.Name, ordinal);
        }
        if (isTriggerFunction)
        {
            context.AddScopedLocal(new Identifier("NEW"));
            context.AddScopedLocal(new Identifier("OLD"));
            context.AddScopedLocal(new Identifier("TG_OP"));
        }

        foreach (ItemRef item in body.GetReferencedItems(context))
        {
            yield return item;
        }
    }

    private static bool IsPlpgsql(Identifier? language)
    {
        return string.Equals(language?.Name, "plpgsql", StringComparison.OrdinalIgnoreCase);
    }
}
