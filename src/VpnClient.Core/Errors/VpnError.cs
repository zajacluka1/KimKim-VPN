namespace VpnClient.Core.Errors;

public enum VpnErrorCode
{
    SourceUnavailable,
    InvalidConfiguration,
    ServerUnavailable,
    ConnectionTimeout,
    AuthenticationFailed,
    EngineUnavailable,
    PermissionDenied,
    TunnelInitializationFailed,
    DnsFailure,
    NetworkUnavailable,
    ConnectionLost,
    UnexpectedError,
}

/// <summary>Внутренняя модель ошибки: код + сообщение для пользователя + техника для журнала (ТЗ §12).</summary>
public sealed class VpnError
{
    public VpnError(
        VpnErrorCode code,
        string userMessage,
        string technicalDescription,
        bool isRetryable,
        Exception? innerException = null)
    {
        Code = code;
        UserMessage = userMessage;
        TechnicalDescription = technicalDescription;
        IsRetryable = isRetryable;
        InnerException = innerException;
    }

    public VpnErrorCode Code { get; }

    public string UserMessage { get; }

    public string TechnicalDescription { get; }

    public bool IsRetryable { get; }

    public Exception? InnerException { get; }
}
