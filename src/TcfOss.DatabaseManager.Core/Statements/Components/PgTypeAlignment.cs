using TcfOss.StringEnumGenerator;

namespace TcfOss.DatabaseManager.Core.Statements.Components;

[StringEnum("char")]
[StringEnum("int2", equivalentValues: "smallint")]
[StringEnum("int4", equivalentValues: ["int", "integer"])]
[StringEnum("double", equivalentValues: ["float8"])]
public sealed partial class PgTypeAlignment;
