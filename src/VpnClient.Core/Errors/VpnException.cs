namespace VpnClient.Core.Errors;

/// <summary>Исключение, переносящее внутреннюю модель ошибки (ТЗ §12) через слои.</summary>
public sealed class VpnException : Exception
{
    public VpnException(VpnError error)
        : base(error.TechnicalDescription) => Error = error;

    public VpnException(VpnError error, Exception innerException)
        : base($"{error.TechnicalDescription} [{innerException.Message}]", innerException) => Error = error;

    public VpnError Error { get; }
}
