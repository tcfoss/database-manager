using TcfOss.StringEnumGenerator;

namespace TcfOss.DatabaseManager.Core.Statements.Attributes;

[StringEnum("FROM")]
[StringEnum("LOCALE")]
[StringEnum("LC_COLLATE")]
[StringEnum("LC_CTYPE")]
[StringEnum("PROVIDER")]
[StringEnum("DETERMINISTIC")]
[StringEnum("RULES")]
[StringEnum("VERSION")]
public sealed partial class PgCollationOptionName;
