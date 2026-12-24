using System;

namespace CfxSetup.Core
{
    public enum Severity { Warning, Error }

    /// <summary>一項檢查結果。只存代碼與參數，顯示文字由語言檔決定，所以核心不含任何介面文字。</summary>
    public sealed class Issue
    {
        public Severity Severity { get; }
        public string Code { get; }
        public object[] Args { get; }

        private Issue(Severity severity, string code, object[] args)
        {
            Severity = severity;
            Code = code;
            Args = args;
        }

        public static Issue Error(string code, params object[] args) => new Issue(Severity.Error, code, args);
        public static Issue Warning(string code, params object[] args) => new Issue(Severity.Warning, code, args);
    }

    /// <summary>檔案內容無法使用時丟出。</summary>
    public sealed class CfxFileException : Exception
    {
        public Issue Issue { get; }

        public CfxFileException(string code, params object[] args)
            : base(code + ": " + string.Join(", ", args))
        {
            Issue = Issue.Error(code, args);
        }
    }

    public static class IssueCodes
    {
        public const string InvalidJson = "E-101";
        public const string MissingField = "E-102";
        public const string HandleMismatch = "E-103";
        public const string InvalidHandle = "E-104";
        public const string InvalidNetworkUri = "E-105";
        public const string MachineTypeRequired = "E-106";
        public const string LineRequired = "E-107";
        public const string DuplicateHandle = "E-108";
        public const string DuplicateHost = "E-109";
        public const string InvalidSieConfig = "E-111";
        public const string NotCfxEndpoint = "E-112";
        public const string ReleaseTampered = "E-113";
        public const string SieLocked = "E-114";
        public const string NoSetup = "E-301";
        public const string NoRecipe = "E-302";
        public const string InvalidRecipe = "E-303";
        public const string WrongComputer = "E-304";
        public const string WindowNotFound = "E-305";
        public const string MultipleWindows = "E-306";
        public const string ElementNotFound = "E-307";
        public const string MultipleElements = "E-308";
        public const string ElementDisabled = "E-309";
        public const string ReadBackMismatch = "E-311";
        public const string UnexpectedWindow = "E-312";
        public const string WaitTimeout = "E-313";
        public const string Cancelled = "E-314";
        public const string AccessDenied = "E-315";
        public const string ValuesChanged = "E-316";
        public const string LogFailed = "E-317";
        public const string UiError = "E-318";
        public const string UnlockFailed = "E-319";
        public const string OpenFailed = "E-320";
        public const string FocusFailed = "E-321";
        public const string ProgramNotRunning = "E-331";
        public const string ManyVersions = "E-332";
        public const string PortInUse = "E-333";
        public const string PortStillInUse = "E-334";
        public const string CannotClose = "E-335";
        public const string NotStarted = "E-336";
        public const string NotListening = "E-337";
        public const string LineDiffers = "W-201";
    }
}
