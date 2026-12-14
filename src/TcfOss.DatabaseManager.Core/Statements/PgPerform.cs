using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Core.Statements;

public record PgPerform : SimpleSelect
{
    public PgPerform(SqlValueList<SimpleSelectItem> selections) : base(selections) { }

    internal PgPerform(SimpleSelect query) : base(query) { }

    protected override string QueryKeyword => "PERFORM";

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        using ReferencedItemsManager.TableScope scope = context.EnterTableScope();
        foreach (ItemRef item in base.GetReferencedItems(context))
        {
            yield return item;
        }
    }
}
