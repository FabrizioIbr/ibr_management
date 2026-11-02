-- 2026-11-02: AuthType en IntegrationConnections.
-- Define cómo se autentica cada conexión y qué secretos se resuelven:
--   'ApiKeyHeader'        token fijo en el header de AuthHeaderName (Buk con auth_token).
--   'OAuth2RefreshToken'  Drive/Gmail: se canjea el refresh token y va en Authorization: Bearer.
--                         Resuelve {SecretKey sin el último segmento}:ClientId, :ClientSecret, :RefreshToken.
--   'None'                API pública, sin credencial.
-- Idempotente: se puede volver a ejecutar sin efecto.

IF COL_LENGTH('IntegrationConnections', 'AuthType') IS NULL
    ALTER TABLE IntegrationConnections
        ADD AuthType NVARCHAR(30) NOT NULL
            CONSTRAINT DF_IntegrationConnections_AuthType DEFAULT 'ApiKeyHeader';
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_IntegrationConnections_AuthType')
    ALTER TABLE IntegrationConnections
        ADD CONSTRAINT CK_IntegrationConnections_AuthType
            CHECK (AuthType IN ('ApiKeyHeader','OAuth2RefreshToken','None'));
GO
