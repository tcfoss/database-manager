using System.Diagnostics.CodeAnalysis;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Expressions;
// using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

public closed record ItemRef(ItemType Type)
{
    public abstract SqlValueList<Identifier> Identifiers { get; }
    // public abstract SourceRef? Source { get; }

    // public bool IsTable => Type == ItemType.Table;

    // [MemberNotNullWhen(true, nameof(ObjectHandle))]
    // public bool IsObject => Type == ItemType.Table
    //         || Type == ItemType.View
    //         || Type == ItemType.Procedure
    //         || Type == ItemType.Function;

    public ObjectHandle? ObjectHandle { get; init; }
    public LocalNameBinding? LocalBinding { get; init; }
    public ReferenceBindingTime? BindingTime { get; init; }

    [MemberNotNullWhen(true, nameof(ColumnIdentifier))]
    [MemberNotNullWhen(true, nameof(ObjectHandle))]
    public bool IsColumn => Type is ItemType.TableColumn or ItemType.ViewColumn;

    public ColumnIdentifier? ColumnIdentifier { get; init; }

    public sealed record ObjectNameRef(ItemType Type, ObjectName Name)
        : ItemRef(Type)
    {
        /// <summary>
        /// Whether object lookup found no declaration, as opposed to finding ambiguous candidates.
        /// </summary>
        public bool IsUndeclared { get; init; }

        public override SqlValueList<Identifier> Identifiers => Name.Values;
        // public override SourceRef? Source => Name.Source;
    }

    public sealed record SingleIdentifierRef(ItemType Type, SingleIdentifier Identifier)
        : ItemRef(Type)
    {
        public override SqlValueList<Identifier> Identifiers => [Identifier.Identifier];
        // public override SourceRef? Source => Identifier.Source;
    }

    public sealed record CompoundIdentifierRef(ItemType Type, CompoundIdentifier Identifier)
        : ItemRef(Type)
    {
        public override SqlValueList<Identifier> Identifiers => Identifier.Identifiers;
        // public override SourceRef? Source => Identifier.Source;
    }

    public sealed record LocalTargetRef(ItemType Type, ObjectName Target) : ItemRef(Type)
    {
        public override SqlValueList<Identifier> Identifiers => Target.Values;
    }

    public sealed record UnanalyzedContentRef(UnanalyzedContentKind Kind) : ItemRef(ItemType.UnanalyzedContent)
    {
        public override SqlValueList<Identifier> Identifiers => [];
    }

    public sealed record PositionalParameterRef(ItemType Type, PositionalParameter Parameter) : ItemRef(Type)
    {
        public override SqlValueList<Identifier> Identifiers =>
            [new Identifier(FormattableString.Invariant($"${Parameter.Number}")) { Source = Parameter.Source }];
    }
}
