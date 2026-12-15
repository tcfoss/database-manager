using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Attributes;

namespace TcfOss.DatabaseManager.Core.Statements;

public record CreatePolicy(Identifier Name, ObjectName Table) : Statement
{
    public PgPolicyMode? Mode { get; init; }
    public PgPolicyCommand Command { get; init; } = PgPolicyCommand.All;
    public SqlValueList<Account>? Roles { get; init; }
    public Expression? Using { get; init; }
    public Expression? WithCheck { get; init; }

    public override void ToSql(SqlTextWriter writer)
    {
        writer.WriteSql($"CREATE POLICY {Name} ON {Table}");
        WriteOptions(writer);
        if (Roles != null)
        {
            writer.WriteSql($" TO {Roles}");
        }
        if (Using != null)
        {
            writer.WriteSql($" USING ({Using})");
        }
        if (WithCheck != null)
        {
            writer.WriteSql($" WITH CHECK ({WithCheck})");
        }
    }

    public override void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        Meta.FormatPreNonSql(writer, manager);
        writer.WriteSqlI("CREATE POLICY ");
        Name.FormatSql(writer, manager);
        writer.Write(" ON ");
        Table.FormatSql(writer, manager);
        WriteOptions(writer);
        if (Roles != null)
        {
            writer.Write(" TO ");
            var roles = new DelimitedWriter(writer, ", ");
            foreach (Account role in Roles)
            {
                if (role is Account.Identity { Name.QuoteStyle: ExtendedQuoteStyle.None } identity
                    && string.Equals(identity.Name.Name, "public", StringComparison.OrdinalIgnoreCase))
                {
                    // Do not let identifier formatting quote the PUBLIC pseudo-role.
                    roles.Write("PUBLIC");
                }
                else
                {
                    roles.FormatSql(role, manager);
                }
            }
        }
        if (Using != null)
        {
            writer.Write(" USING (");
            Using.FormatSql(writer, manager);
            writer.Write(")");
        }
        if (WithCheck != null)
        {
            writer.Write(" WITH CHECK (");
            WithCheck.FormatSql(writer, manager);
            writer.Write(")");
        }
        Meta.FormatPostNonSql(writer, manager);
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        ItemRef? table = context.CreateDeclaredObjectRef(Table, ObjectType.Table, ItemType.Table);
        if (table != null)
        {
            yield return table;
        }
        if (Using != null)
        {
            foreach (ItemRef item in Using.GetReferencedItems(context))
            {
                yield return item;
            }
        }
        if (WithCheck != null)
        {
            foreach (ItemRef item in WithCheck.GetReferencedItems(context))
            {
                yield return item;
            }
        }
    }

    private void WriteOptions(SqlTextWriter writer)
    {
        if (Mode != null)
        {
            writer.WriteSql($" AS {Mode}");
        }
        if (Command != PgPolicyCommand.All)
        {
            writer.WriteSql($" FOR {Command}");
        }
    }
}
