using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;

namespace TcfOss.DatabaseManager.Postgres.Configuration;

public static class DefaultSettings
{
    public static PgAttributeDefaults GetAttributeDefaults()
    {
        return new PgAttributeDefaults
        {
            FunctionDataRelation = null,
            ProcedureDataRelation = null,
            FunctionSecurityContext = SecurityContext.Invoker,
            ProcedureSecurityContext = SecurityContext.Invoker,
            ViewSecurityContext = SecurityContext.Definer,
            FunctionParameterDirection = RoutineParameterDirection.In,
            ProcedureParameterDirection = RoutineParameterDirection.In
        };
    }

    public static NormalizationSettings GetNormalizationDefaults()
    {
        return new NormalizationSettings
        {
            IdentifierQuotationHandling = IdentifierQuotationHandling.Always,
            CteDeclarationNameQuotationHandling = IdentifierQuotationHandling.Always
        };
    }
}
