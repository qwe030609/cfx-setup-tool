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
        public const string FileNameMismatch = "E-104";
        public const string InvalidNetworkUri = "E-105";
        public const string MachineTypeRequired = "E-106";
        public const string LineRequired = "E-107";
        public const string DuplicateHandle = "E-108";
        public const string DuplicateHost = "E-109";
        public const string OutputIsSourceFolder = "E-110";
        public const string InvalidSieConfig = "E-111";
        public const string LineDiffers = "W-201";
    }
}
