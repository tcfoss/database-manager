using TcfOss.StringEnumGenerator;

namespace TcfOss.DatabaseManager.Core.Statements.Attributes;

[StringEnum("PERMISSIVE")]
[StringEnum("RESTRICTIVE")]
public sealed partial class PgPolicyMode;
