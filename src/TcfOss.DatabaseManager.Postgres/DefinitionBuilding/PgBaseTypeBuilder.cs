using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using Option = TcfOss.DatabaseManager.Core.Statements.Components.PgStatementBaseTypeOption;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgBaseTypeBuilder(PgTypeResolutionManager typeResolver)
{
    private readonly PgTypeResolutionManager _typeResolver = typeResolver;

    public PgCustomType.Base Build(CreateType.PgBase statement, ObjectIdentifier name, SourceRef source)
    {
        var options = new Dictionary<PgBaseTypeOptionName, Option>();
        foreach (Option option in statement.Options)
        {
            if (!options.TryAdd(option.Name, option))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(option.Name.ToString(), "type", name, source);
            }
        }

        DataType? like = Resolve(Get<Option.Like>(PgBaseTypeOptionName.Like));

        return new PgCustomType.Base(name, new PgBaseTypeOptions(
            GetFunction(Get<Option.Input>(PgBaseTypeOptionName.Input)) ?? throw Unsupported(PgBaseTypeOptionName.Input),
            GetFunction(Get<Option.Output>(PgBaseTypeOptionName.Output)) ?? throw Unsupported(PgBaseTypeOptionName.Output))
        {
            Receive = GetFunction(Get<Option.Receive>(PgBaseTypeOptionName.Receive)),
            Send = GetFunction(Get<Option.Send>(PgBaseTypeOptionName.Send)),
            TypmodIn = GetFunction(Get<Option.TypmodIn>(PgBaseTypeOptionName.TypmodIn)),
            TypmodOut = GetFunction(Get<Option.TypmodOut>(PgBaseTypeOptionName.TypmodOut)),
            Analyze = GetFunction(Get<Option.Analyze>(PgBaseTypeOptionName.Analyze)),
            Subscript = GetFunction(Get<Option.Subscript>(PgBaseTypeOptionName.Subscript)),
            Like = like,
            InternalLength = Get<Option.InternalLength>(PgBaseTypeOptionName.InternalLength)?.Length ?? (like == null ? new PgInternalTypeLength.Variable() : null),
            PassedByValue = Get<Option.PassedByValue>(PgBaseTypeOptionName.PassedByValue)?.Value ?? (like == null ? false : null),
            Alignment = Get<Option.Alignment>(PgBaseTypeOptionName.Alignment)?.Value ?? (like == null ? PgTypeAlignment.Int4 : null),
            Storage = Get<Option.Storage>(PgBaseTypeOptionName.Storage)?.Value ?? (like == null ? PgColumnStorageMode.Plain : null),
            Category = Get<Option.Category>(PgBaseTypeOptionName.Category)?.Value.GetDecodedText() ?? "U",
            Preferred = Get<Option.Preferred>(PgBaseTypeOptionName.Preferred)?.Value ?? false,
            Default = Get<Option.Default>(PgBaseTypeOptionName.Default)?.Value.GetDecodedText(),
            Element = Resolve(Get<Option.Element>(PgBaseTypeOptionName.Element)),
            Delimiter = Get<Option.Delimiter>(PgBaseTypeOptionName.Delimiter)?.Value.GetDecodedText() ?? ",",
            Collatable = Get<Option.Collatable>(PgBaseTypeOptionName.Collatable)?.Value ?? false
        });

        T? Get<T>(PgBaseTypeOptionName optionName) where T : Option
        {
            return options.TryGetValue(optionName, out Option? option) ? (T)option : null;
        }

        static PgTypeSupportFunction? GetFunction(Option.Function? option)
        {
            return option == null ? null : new PgTypeSupportFunction(option.Value);
        }

        DataType? Resolve(Option.TypeReference? option)
        {
            return option == null ? null : _typeResolver.ResolveStoredType(option.Value, name, source);
        }

        DefinitionException Unsupported(PgBaseTypeOptionName option)
        {
            return new DefinitionException($"PostgreSQL base type option {option}", source);
        }
    }
}
