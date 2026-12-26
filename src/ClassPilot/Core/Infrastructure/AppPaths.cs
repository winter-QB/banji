namespace ClassPilot.Core.Infrastructure;

/// <summary>应用运行期用到的所有本地路径。</summary>
public static class AppPaths
{
    public const string AppName = "ClassPilot";
    public const string AppId = "ClassPilot";
    /// <summary>v1.14.0：仅用于首次启动时迁移旧版数据目录，不再作为正式路径。</summary>
    private const string LegacyAppId = "Banji";

    private static string _root = "";
    private static string _logs = "";

    /// <summary>
    /// %APPDATA%\ClassPilot（正式数据目录）。
    /// 若设置了 CLASSPILOT_INSTANCE_SUFFIX 环境变量（仅开发/QA），数据目录隔离为 %APPDATA%\ClassPilot-qa-&lt;suffix&gt;，
    /// 避免并行测试实例与用户正在运行的ClassPilot互相覆盖设置/花名册。
    /// </summary>
    public static string Root
    {
        get
        {
            if (string.IsNullOrEmpty(_root))
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var suffix = Environment.GetEnvironmentVariable("CLASSPILOT_INSTANCE_SUFFIX");
                var folder = AppId;
                var legacyFolder = LegacyAppId;
                if (!string.IsNullOrWhiteSpace(suffix))
                {
                var safe = new string(suffix.Where(char.IsLetterOrDigit).ToArray());
                    if (safe.Length == 0) safe = "qa";
                    folder = $"{AppId}-qa-{safe}";
                    legacyFolder = $"{LegacyAppId}-qa-{safe}";
                }
                var rootPath = Path.Combine(appData, folder);
                var legacyPath = Path.Combine(appData, legacyFolder);
                if (!Directory.Exists(rootPath) && Directory.Exists(legacyPath))
                {
                    MigrateLegacyData(legacyPath, rootPath);
                }
                _root = rootPath;
                Directory.CreateDirectory(_root);
            }
            return _root;
        }
    }

    private static void MigrateLegacyData(string source, string destination)
    {
        try
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                // 日志不迁移；AI 模型文件体积大且旧设置里的绝对路径仍然有效，保留在原处继续可用。
                if (string.Equals(first, "logs", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(first, "models", StringComparison.OrdinalIgnoreCase) ||
                    relative.Replace('\\', '/').StartsWith("remote-files/uploads/", StringComparison.OrdinalIgnoreCase))
                    continue;
                var target = Path.Combine(destination, relative);
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (!File.Exists(target)) File.Copy(file, target);
            }
        }
        catch
        {
            // 迁移失败时保持新目录为空继续启动，不阻塞程序；用户仍可手动把旧目录文件复制过来。
        }
    }

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string RostersFile => Path.Combine(Root, "rosters.json");
    public static string TimetableFile => Path.Combine(Root, "timetable.json");
    public static string OverridesFile => Path.Combine(Root, "overrides.json");
    public static string PickHistoryFile => Path.Combine(Root, "pick-history.json");

    /// <summary>%APPDATA%\ClassPilot\logs</summary>
    public static string LogsDir
    {
        get
        {
            if (string.IsNullOrEmpty(_logs))
            {
                _logs = Path.Combine(Root, "logs");
                Directory.CreateDirectory(_logs);
            }
            return _logs;
        }
    }

    /// <summary>可执行文件所在目录（便携版资源/默认数据根）。</summary>
    public static string AppBaseDir => AppContext.BaseDirectory;

    /// <summary>程序内置资源目录（音频/模板等随 exe 复制）。</summary>
    public static string AssetsDir => Path.Combine(AppBaseDir, "Assets");

    public static string AudioDir => Path.Combine(AssetsDir, "Audio");
    public static string TemplatesDir => Path.Combine(AssetsDir, "Templates");

    // =========================================================================
    // v1.15：优先落在 D 盘的运行期目录（用户要求代码/缓存/临时文件只用 D 盘）。
    // 若机器上没有 D 盘，则回退到数据目录下的同名子目录，保证功能仍可用。
    // =========================================================================

    private const string DataRootOnD = @"D:\ClassPilotData";

    /// <summary>自动更新安装包与更新脚本目录：D:\ClassPilotData\updates；无 D 盘时为数据目录\updates。</summary>
    public static string UpdateDir => ResolveDataDir("updates");

    /// <summary>语音合成等临时文件目录：D:\ClassPilotData\tmp；无 D 盘时为数据目录\tmp。</summary>
    public static string TempDir => ResolveDataDir("tmp");

    private static string ResolveDataDir(string leaf)
    {
        try
        {
            if (Directory.Exists(@"D:\")) return Path.Combine(DataRootOnD, leaf);
        }
        catch
        {
            // 探测 D 盘失败时走回退路径
        }
        return Path.Combine(Root, leaf);
    }
}
