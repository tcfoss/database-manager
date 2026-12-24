using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Core.DatabaseObjects;

public interface IHavePseudoTables
{
    PseudoTableSet ToPseudoTableSet(SchemaIdentifier? schemaId);
}
