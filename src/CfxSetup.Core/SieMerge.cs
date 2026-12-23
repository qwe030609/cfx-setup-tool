using System.Collections.Generic;
using System.Linq;

namespace CfxSetup.Core
{
    public enum SieChangeKind { Add, Update, Keep, Remove }

    public sealed class SieChange
    {
        public SieChangeKind Kind { get; }
        public string Line { get; }
        public string? CurrentIp { get; }
        public string? NewIp { get; }

        public SieChange(SieChangeKind kind, string line, string? currentIp, string? newIp)
        {
            Kind = kind;
            Line = line;
            CurrentIp = currentIp;
            NewIp = newIp;
        }
    }

    /// <summary>匯入新的 SIE 清單：先比對，確認後才套用。</summary>
    public static class SieMerge
    {
        /// <summary>內容相同的線體不列出；新檔案中沒有的線體列為保留。</summary>
        public static IReadOnlyList<SieChange> Preview(SieConfig current, SieConfig incoming)
        {
            var changes = new List<SieChange>();
            foreach (var line in incoming.Lines)
            {
                var old = current.Find(line.Line);
                if (old == null)
                    changes.Add(new SieChange(SieChangeKind.Add, line.Line, null, line.SieIp));
                else if (old.SieIp != line.SieIp)
                    changes.Add(new SieChange(SieChangeKind.Update, old.Line, old.SieIp, line.SieIp));
            }
            changes.AddRange(current.Lines
                .Where(l => incoming.Find(l.Line) == null)
                .Select(l => new SieChange(SieChangeKind.Keep, l.Line, l.SieIp, null)));
            return changes;
        }

        /// <summary>還原版本時的完整差異：目標版本沒有的線體會移除，相同的不列出。</summary>
        public static IReadOnlyList<SieChange> Diff(SieConfig current, SieConfig target) =>
            Preview(current, target)
                .Select(c => c.Kind == SieChangeKind.Keep ? new SieChange(SieChangeKind.Remove, c.Line, c.CurrentIp, null) : c)
                .ToList();

        /// <summary>套用選取的項目。埠號與廠區名稱採用新檔案的內容。</summary>
        public static SieConfig Apply(SieConfig current, SieConfig incoming, IEnumerable<SieChange> selected)
        {
            var result = new SieConfig(incoming.Site.Length > 0 ? incoming.Site : current.Site, incoming.Port, current.Lines);
            foreach (var change in selected.Where(c => c.Kind != SieChangeKind.Keep))
                result = result.With(new SieLine(change.Line, change.NewIp!));
            return result;
        }
    }
}
