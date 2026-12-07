using TcfOss.StringEnumGenerator;

namespace TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;

[StringEnum("RANGE")]
[StringEnum("LIST")]
[StringEnum("HASH")]
public sealed partial class PgPartitionStrategy;
