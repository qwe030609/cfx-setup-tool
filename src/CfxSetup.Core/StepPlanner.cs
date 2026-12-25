using System;
using System.Collections.Generic;
using System.Linq;

namespace CfxSetup.Core
{
    /// <summary>自動產生的流程。Notes 是需要使用者留意的事項代碼，文字由語言檔決定。</summary>
    public sealed class StepPlan
    {
        public List<RecipeAction> Before { get; } = new List<RecipeAction>();
        public List<RecipeAction> After { get; } = new List<RecipeAction>();

        /// <summary>要設為勾選的核取方塊，例如 Enable。</summary>
        public List<Candidate> TurnOn { get; } = new List<Candidate>();
        public bool RequiresRestart { get; set; }
        public List<string> Notes { get; } = new List<string>();
    }

    /// <summary>
    /// 依按鈕與核取方塊的名稱推出設定流程：填寫 → 儲存 → 斷線 → 重新連線 → 確認已連線。
    /// 只使用名稱明確的按鈕；無法判斷時不猜，改以 Notes 說明。
    /// </summary>
    public static class StepPlanner
    {
        public const string NoFields = "plan_no_fields";
        public const string NoAction = "plan_no_action";
        public const string ManySave = "plan_many_save";
        public const string ManyConnect = "plan_many_connect";
        public const string NoStatus = "plan_no_status";
        public const string ButtonStatus = "plan_button_status";
        public const string Restart = "plan_restart";
        public const string CanRestart = "plan_can_restart";
        private const string RestartableProcess = "CFXService";

        private static readonly string[] SaveNames =
        {
            "update", "save", "apply", "saveconfig", "savesettings", "savesetting", "更新", "儲存", "保存", "套用", "应用", "保存配置", "保存设置", "儲存設定", "储存设置",
        };
        private static readonly string[] DisconnectNames = { "disconnect", "斷線", "断线", "斷開", "断开", "中斷連線", "断开连接" };
        private static readonly string[] ConnectNames = { "connect", "reconnect", "連線", "连线", "連接", "连接", "打开连接", "開啟連線", "打開連接", "建立连接", "建立連線" };
        private static readonly string[] StatusNames = { "isconnected", "connected", "已連線", "已连线", "已連接", "已连接" };
        private static readonly string[] EnableNames = { "enable", "enabled", "啟用", "启用" };

        public static StepPlan Plan(IReadOnlyList<Candidate> candidates)
        {
            var plan = new StepPlan();
            var usable = candidates.Where(c => c.Locator != null).ToList();
            var fields = usable.Where(c => c.Kind == CandidateKind.Text && c.Suggestion.Length > 0).ToList();
            if (fields.Count == 0)
                plan.Notes.Add(NoFields);

            PlanEnable(plan, usable);

            var save = Single(plan, Buttons(usable, SaveNames), ManySave);
            var connect = Single(plan, Buttons(usable, ConnectNames), ManyConnect);
            // 有多個斷線按鈕時，取離連線按鈕最近的那一個，它們是同一組
            var disconnect = connect == null ? null
                : Buttons(usable, DisconnectNames).OrderBy(b => Distance(b.Bounds, connect.Bounds)).FirstOrDefault();
            var status = usable.Where(c => c.Kind == CandidateKind.CheckBox && StatusNames.Contains(Normalize(c.Label))).ToList();
            var connected = status.Count == 1 ? status[0] : null;

            // 沒有狀態勾選框時，如果兩個按鈕剛好只有一個能按，就能由按鈕看出目前是否連線
            bool byButtons = connected == null && connect != null && disconnect != null && connect.IsEnabled != disconnect.IsEnabled;

            // 欄位目前不能編輯，通常是因為連線中，要先斷線才能填寫。
            // 以按鈕判斷時一律先斷線：掃描時可能剛好沒有連線，看不出連線中欄位會停用
            bool disconnectFirst = disconnect != null && (byButtons || fields.Any(f => !f.IsEnabled));
            if (disconnectFirst)
                AddDisconnect(plan.Before, disconnect!, connected, byButtons ? connect : null);
            if (save != null)
                plan.After.Add(Click(save));
            if (connect != null)
            {
                if (disconnect != null && !disconnectFirst)
                    AddDisconnect(plan.After, disconnect, connected, byButtons ? connect : null);
                plan.After.Add(Click(connect));
                if (connected != null)
                    plan.After.Add(Wait(RecipeActionType.WaitChecked, connected, 30000));
                else if (byButtons)
                {
                    plan.After.Add(Wait(RecipeActionType.WaitEnabled, disconnect!, 30000));
                    plan.Notes.Add(ButtonStatus);
                }
                else
                    plan.Notes.Add(NoStatus);
            }
            else if (save != null)
            {
                plan.RequiresRestart = true;
                plan.Notes.Add(Restart);
            }
            else
            {
                plan.Notes.Add(NoAction);
            }
            return plan;
        }

        /// <summary>
        /// CFXService 是獨立的 CFX 小程式，重新啟動不會影響設備動作；其他程式可能是機台主程式，一律不提供。
        /// </summary>
        public static RecipeRestart? PlanRestart(string process, IReadOnlyList<Candidate> candidates)
        {
            if (!string.Equals(process, RestartableProcess, StringComparison.OrdinalIgnoreCase))
                return null;
            Candidate? Field(string name)
            {
                var found = candidates.Where(c => c.Kind == CandidateKind.Text && c.Locator != null && Normalize(c.Label) == name).ToList();
                return found.Count == 1 ? found[0] : null;
            }
            var ip = Field("tcpserverip");
            var port = Field("tcpserverport");
            return new RecipeRestart
            {
                ListenIpId = ip?.Locator, ListenPortId = port?.Locator,
                ListenIp = string.IsNullOrWhiteSpace(ip?.Current) ? null : ip!.Current.Trim(),
                ListenPort = RecipeRestart.ParsePort(port?.Current.Trim()),
            };
        }

        private static void PlanEnable(StepPlan plan, List<Candidate> usable)
        {
            var enable = usable.Where(c => c.Kind == CandidateKind.CheckBox && c.IsEnabled
                && IsCfxEnable(Normalize(c.Label))).ToList();
            if (enable.Count == 1)
                plan.TurnOn.Add(enable[0]);
        }

        /// <summary>只接受單獨的「啟用」、寫明 CFX 的啟用，或自動啟動；「啟用 Modbus」等其他功能不可變更。</summary>
        private static bool IsCfxEnable(string label) =>
            EnableNames.Contains(label)
            || label.StartsWith("autostart", StringComparison.Ordinal)
            || (label.Contains("cfx") && EnableNames.Any(n => label.StartsWith(n, StringComparison.Ordinal)));

        private static List<Candidate> Buttons(IEnumerable<Candidate> usable, string[] names) =>
            usable.Where(c => c.Kind == CandidateKind.Button && names.Contains(Normalize(c.Label))).ToList();

        private static Candidate? Single(StepPlan plan, List<Candidate> found, string manyNote)
        {
            if (found.Count > 1)
                plan.Notes.Add(manyNote);
            return found.Count == 1 ? found[0] : null;
        }

        private static void AddDisconnect(List<RecipeAction> steps, Candidate disconnect, Candidate? connected, Candidate? connectButton)
        {
            var click = Click(disconnect);
            // 原本就沒有連線時，不需要按斷線
            click.OnlyIfChecked = connected?.Locator;
            click.OnlyIfEnabled = connected == null;
            steps.Add(click);
            if (connected != null)
                steps.Add(Wait(RecipeActionType.WaitUnchecked, connected, 15000));
            else if (connectButton != null)
                steps.Add(Wait(RecipeActionType.WaitEnabled, connectButton, 15000));
        }

        private static RecipeAction Click(Candidate c) =>
            new RecipeAction { Type = RecipeActionType.Click, Label = c.Label, AutomationId = c.Locator! };

        private static RecipeAction Wait(RecipeActionType type, Candidate c, int timeoutMs) =>
            new RecipeAction { Type = type, Label = c.Label, AutomationId = c.Locator!, TimeoutMs = timeoutMs };

        private static int Distance(Box a, Box b) =>
            Math.Abs(a.Left + a.Width / 2 - b.Left - b.Width / 2) + Math.Abs(a.CenterY - b.CenterY);

        /// <summary>只留文字與數字並轉小寫，讓 "Dis Connect"、"MC_IP:" 這類寫法都能比對。</summary>
        internal static string Normalize(string text) =>
            new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }
}
