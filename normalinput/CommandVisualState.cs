namespace navigationshurely.normalinput;

public enum CommandVisualState
{
    Default,
    Incomplete,
    Invalid,
    Valid,
    ValidSubtle // The translucent dark state when wasNormalChange && !classic
}
