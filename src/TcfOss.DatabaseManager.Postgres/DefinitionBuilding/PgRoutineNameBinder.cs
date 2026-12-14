using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal static class PgRoutineNameBinder
{
    public static IEnumerable<ItemRef> GetReferencedItems(ObjectIdentifier name,
        IEnumerable<RoutineParameter.Postgres> parameters, Statement body, ReferencedItemsManager context,
        bool isTriggerFunction = false)
    {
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
}
