namespace Ibr.Application.Auth;

/// <summary>Nombres de las políticas de rate limiting compartidas entre Program y los controladores.</summary>
public static class AuthPolicies
{
    /// <summary>Límite por IP sobre el endpoint de login local.</summary>
    public const string Login = "login";
}
