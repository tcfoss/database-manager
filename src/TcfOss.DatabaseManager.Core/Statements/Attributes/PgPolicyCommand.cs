using TcfOss.StringEnumGenerator;

namespace TcfOss.DatabaseManager.Core.Statements.Attributes;

[StringEnum("ALL")]
[StringEnum("SELECT")]
[StringEnum("INSERT")]
[StringEnum("UPDATE")]
[StringEnum("DELETE")]
public sealed partial class PgPolicyCommand;
