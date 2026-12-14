namespace TUnit.Core.Enums;

[Obsolete("Use TUnit.Core.Logging.LogLevel instead. Map None by name because its numeric value differs. This type will be removed in TUnit v2.")]
public enum LogLevel
{
    None = -1,
    Trace = 0,
    Debug = 1,
    Information = 2,
    Warning = 3,
    Error = 4,
    Critical = 5,
}
