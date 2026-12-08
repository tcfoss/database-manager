using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Statements.Components;
using Option = TcfOss.DatabaseManager.Core.Statements.Components.PgStatementBaseTypeOption;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public sealed record PgBaseTypeOptions(ObjectName Input, ObjectName Output)
{
    public ObjectName? Receive { get; init; }
    public ObjectName? Send { get; init; }
    public ObjectName? TypmodIn { get; init; }
    public ObjectName? TypmodOut { get; init; }
    public ObjectName? Analyze { get; init; }
    public ObjectName? Subscript { get; init; }
    public DataType? Like { get; init; } // Null representation properties inherit from LIKE
    public PgInternalTypeLength? InternalLength { get; init; }
    public bool? PassedByValue { get; init; }
    public PgTypeAlignment? Alignment { get; init; }
    public PgColumnStorageMode? Storage { get; init; }
    public string Category { get; init; } = "U";
    public bool Preferred { get; init; }
    public string? Default { get; init; }
    public DataType? Element { get; init; }
    public string Delimiter { get; init; } = ",";
    public bool Collatable { get; init; }

    public SqlValueList<Option> ToStatementOptions()
    {
        SqlValueList<Option> optionList = [
            new Option.Input(Input),
            new Option.Output(Output)
        ];
        if (Receive != null)
        {
            optionList.Add(new Option.Receive(Receive));
        }
        if (Send != null)
        {
            optionList.Add(new Option.Send(Send));
        }
        if (TypmodIn != null)
        {
            optionList.Add(new Option.TypmodIn(TypmodIn));
        }
        if (TypmodOut != null)
        {
            optionList.Add(new Option.TypmodOut(TypmodOut));
        }
        if (Analyze != null)
        {
            optionList.Add(new Option.Analyze(Analyze));
        }
        if (Subscript != null)
        {
            optionList.Add(new Option.Subscript(Subscript));
        }
        if (Like != null)
        {
            optionList.Add(new Option.Like(Like));
        }
        if (InternalLength != null)
        {
            optionList.Add(new Option.InternalLength(InternalLength));
        }
        if (PassedByValue != null)
        {
            optionList.Add(new Option.PassedByValue(PassedByValue.Value));
        }
        if (Alignment != null)
        {
            optionList.Add(new Option.Alignment(Alignment));
        }
        if (Storage != null)
        {
            optionList.Add(new Option.Storage(Storage));
        }
        optionList.Add(new Option.Category(Value.SingleQuotedString.FromDecoded(Category)));
        optionList.Add(new Option.Preferred(Preferred));
        if (Default != null)
        {
            optionList.Add(new Option.Default(Value.SingleQuotedString.FromDecoded(Default)));
        }
        if (Element != null)
        {
            optionList.Add(new Option.Element(Element));
        }
        optionList.Add(new Option.Delimiter(Value.SingleQuotedString.FromDecoded(Delimiter)));
        optionList.Add(new Option.Collatable(Collatable));
        return optionList;
    }
}
