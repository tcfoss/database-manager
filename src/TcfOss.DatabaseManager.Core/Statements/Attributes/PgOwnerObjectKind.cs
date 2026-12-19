using TcfOss.StringEnumGenerator;

namespace TcfOss.DatabaseManager.Core.Statements.Attributes;

[StringEnum("VIEW")]
[StringEnum("TYPE")]
[StringEnum("DOMAIN")]
[StringEnum("COLLATION")]
public sealed partial class PgOwnerObjectKind;
