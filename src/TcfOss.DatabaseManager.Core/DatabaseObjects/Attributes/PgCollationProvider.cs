using TcfOss.StringEnumGenerator;

namespace TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;

[StringEnum("builtin", "BuiltIn")]
[StringEnum("icu", "Icu")]
[StringEnum("libc", "Libc")]
public sealed partial class PgCollationProvider;
