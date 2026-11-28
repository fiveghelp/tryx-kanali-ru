using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Русификатор TRYX KANALI")]
[assembly: AssemblyDescription("Установка и удаление русского интерфейса KANALI 2.7.0")]
[assembly: AssemblyVersion("2.7.0.1")]

internal static class Installer {
    internal const string Title = "Русификатор TRYX KANALI 2.7.0";
    internal const string Original = "4A37478091CE1D28E98371649ED1A88142BEBF00DCBDB8DA202108352BDD43BF";
    internal const string Russian = "511F4BE4507A19E7420FDA34D6441CFB48CA78BE0D804B368A6E4F9397E286EB";
    internal static string Hash(string file) {
        using (var stream = File.OpenRead(file))
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
    internal static string Exe(string dir) { return Path.Combine(dir, "KANALI.exe"); }
    internal static string Archive(string dir) { return Path.Combine(dir, @"resources\app.asar"); }
    internal static bool HasApp(string dir) { return File.Exists(Exe(dir)) && File.Exists(Archive(dir)); }
    internal static bool NeedsElevation(string dir) {
        string probe = Path.Combine(Path.GetDirectoryName(Archive(dir)), Guid.NewGuid().ToString("N") + ".tmp");
        try {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) {}
            using (File.Open(Archive(dir), FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {}
            return false;
        } catch (UnauthorizedAccessException) { return true; }
          catch (IOException) { return true; }
    }
    static bool SameApp(Process p, string exe) {
        try {
            return p.SessionId == Process.GetCurrentProcess().SessionId &&
                String.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase);
        } catch (Win32Exception) { return false; }
          catch (InvalidOperationException) { return false; }
    }
    internal static string FindApp() {
        foreach (var p in Process.GetProcessesByName("KANALI")) using (p) {
            try {
                string dir = Path.GetDirectoryName(p.MainModule.FileName);
                if (HasApp(dir)) return dir;
            } catch (Win32Exception) {} catch (InvalidOperationException) {}
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "KANALI");
    }
    static void CloseApp(string exe) {
        foreach (var p in Process.GetProcessesByName("KANALI")) using (p) {
            if (SameApp(p, exe)) { try { p.CloseMainWindow(); } catch (InvalidOperationException) {} }
        }
        Thread.Sleep(800);
        foreach (var p in Process.GetProcessesByName("KANALI")) using (p) {
            if (!SameApp(p, exe)) continue;
            try {
                if (!p.HasExited) p.Kill();
                if (!p.WaitForExit(8000)) throw new IOException("Закройте KANALI и повторите установку.");
            } catch (InvalidOperationException) {}
        }
    }
    static void CopyBytes(Stream from, Stream to, long count, byte[] buffer) {
        while (count > 0) {
            int n = from.Read(buffer, 0, (int)Math.Min(count, buffer.Length));
            if (n == 0) throw new EndOfStreamException();
            to.Write(buffer, 0, n);
            count -= n;
        }
    }
    static void BuildTranslation(string archive, Stream output) {
        using (var source = File.OpenRead(archive))
        using (var packed = Assembly.GetExecutingAssembly().GetManifestResourceStream("translation.gz"))
        using (var patch = new GZipStream(packed, CompressionMode.Decompress))
        using (var reader = new BinaryReader(patch)) {
            var buffer = new byte[65536];
            while (true) {
                int offset = reader.ReadInt32(), skip = reader.ReadInt32(), length = reader.ReadInt32();
                if (offset == -1) break;
                if (offset < source.Position || skip < 0 || length < 0 || (long)offset + skip > source.Length)
                    throw new InvalidDataException("Повреждены данные перевода.");
                CopyBytes(source, output, offset - source.Position, buffer);
                source.Position += skip;
                CopyBytes(patch, output, length, buffer);
            }
            source.CopyTo(output);
        }
    }
    // This worker only changes the resources. The original, unelevated process handles HKCU and startup.
    internal static void Apply(string dir, bool restore) {
        dir = Path.GetFullPath(dir);
        if (!HasApp(dir)) throw new IOException("В выбранной папке не найдены файлы KANALI.");
        string archive = Archive(dir), backup = archive + ".original-2.7.0";
        string current = Hash(archive);
        if (current != Original && current != Russian)
            throw new InvalidDataException("Нужна Windows-сборка KANALI 2.7.0 от 10 ноября 2026 года. Эта сборка отличается.");
        if (File.Exists(backup) && Hash(backup) != Original)
            throw new InvalidDataException("Контрольная сумма резервной копии не совпала. Проверьте файл " + backup);
        bool change = current != (restore ? Original : Russian);
        if (current == Russian && !File.Exists(backup))
            throw new IOException("Исходная резервная копия отсутствует. Восстановите KANALI официальным установщиком.");
        string stage = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try {
            if (change) {
                using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    created = true;
                    if (restore) { using (var original = File.OpenRead(backup)) original.CopyTo(stream); }
                    else BuildTranslation(archive, stream);
                    stream.Flush(true);
                }
                if (Hash(stage) != (restore ? Original : Russian)) throw new IOException("Проверка подготовленного файла не пройдена.");
            }
            CloseApp(Exe(dir));
            if (Hash(archive) != current) throw new IOException("Файлы программы изменились. Повторите операцию.");
            if (change) File.Replace(stage, archive, File.Exists(backup) ? null : backup);
        } finally { if (created && File.Exists(stage)) File.Delete(stage); }
    }
    [STAThread] static int Main(string[] args) {
        Application.EnableVisualStyles();
        try {
            if (args.Length == 2 && (args[0] == "--install" || args[0] == "--restore")) {
                using (var gate = new Mutex(false, @"Local\TryxKanaliTranslationWorker")) {
                    try { if (!gate.WaitOne(0)) throw new IOException("Уже запущен другой установщик."); }
                    catch (AbandonedMutexException) {}
                    try { Apply(args[1], args[0] == "--restore"); } finally { gate.ReleaseMutex(); }
                }
            } else if (args.Length == 0) {
                using (var gate = new Mutex(false, @"Local\TryxKanaliTranslationUI")) {
                    try { if (!gate.WaitOne(0)) throw new IOException("Установщик уже открыт."); }
                    catch (AbandonedMutexException) {}
                    try { Application.Run(new SetupForm()); } finally { gate.ReleaseMutex(); }
                }
            } else return 2;
            return 0;
        } catch (Exception e) { MessageBox.Show(e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
    }
}

internal sealed class SetupForm : Form {
    readonly TextBox folder = new TextBox { ReadOnly = true, Dock = DockStyle.Fill };
    readonly Button browse = new Button { Text = "Выбрать…", AutoSize = true };
    readonly Button install = new Button { Text = "Установить", AutoSize = true };
    readonly Button restore = new Button { Text = "Вернуть оригинал", AutoSize = true };
    readonly Label status = new Label { AutoSize = true };
    bool busy;
    public SetupForm() {
        Text = Installer.Title; Font = SystemFonts.MessageBoxFont; AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink; FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        var layout = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 370));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Папка установленной программы KANALI", AutoSize = true }, 0, 0);
        layout.Controls.Add(folder, 0, 1); layout.Controls.Add(browse, 1, 1);
        var note = new Label { MaximumSize = new Size(450, 0), AutoSize = true, Margin = new Padding(3, 10, 3, 10),
            Text = "KANALI перезапустится. Сохраните изменения и дождитесь окончания обновления прошивки или передачи обоев." };
        layout.Controls.Add(note, 0, 2); layout.SetColumnSpan(note, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.Add(install); buttons.Controls.Add(restore);
        layout.Controls.Add(buttons, 0, 3); layout.SetColumnSpan(buttons, 2);
        layout.Controls.Add(status, 0, 4); layout.SetColumnSpan(status, 2); Controls.Add(layout);
        folder.Text = Installer.FindApp(); AcceptButton = install;
        browse.Click += delegate { Pick(); };
        install.Click += async delegate { await Run(false); };
        restore.Click += async delegate { await Run(true); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) e.Cancel = true; };
    }
    bool Pick() {
        using (var pick = new OpenFileDialog { Title = "Выберите установленный KANALI.exe", Filter = "KANALI.exe|KANALI.exe" }) {
            if (pick.ShowDialog(this) != DialogResult.OK) return false;
            folder.Text = Path.GetDirectoryName(pick.FileName);
            return Installer.HasApp(folder.Text);
        }
    }
    async Task Run(bool removing) {
        if (!Installer.HasApp(folder.Text) && !Pick()) return;
        string dir = folder.Text;
        busy = true; install.Enabled = restore.Enabled = browse.Enabled = false;
        status.Text = "Проверка и подготовка файлов…";
        try {
            var info = new ProcessStartInfo(Application.ExecutablePath, (removing ? "--restore " : "--install ") + "\"" + dir + "\"") {
                UseShellExecute = true, Verb = Installer.NeedsElevation(dir) ? "runas" : "", WorkingDirectory = Environment.SystemDirectory
            };
            int result = await Task.Run(delegate {
                using (var child = Process.Start(info)) { child.WaitForExit(); return child.ExitCode; }
            });
            if (result != 0) { status.Text = "Операция не завершена."; return; }
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\KANALI")) {
                if (!removing) key.SetValue("Language", "ru");
                else if (String.Equals(key.GetValue("Language") as string, "ru", StringComparison.OrdinalIgnoreCase))
                    key.SetValue("Language", "en");
            }
            Process.Start(new ProcessStartInfo(Installer.Exe(dir)) { WorkingDirectory = dir, UseShellExecute = false });
            status.Text = removing ? "Исходные файлы восстановлены." : "Русский язык установлен.";
            MessageBox.Show(this, status.Text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            busy = false; Close();
        } catch (Win32Exception e) {
            status.Text = e.NativeErrorCode == 1223 ? "Запрос прав отменён." : e.Message;
        } catch (Exception e) {
            MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); status.Text = "Операция не завершена.";
        } finally { busy = false; install.Enabled = restore.Enabled = browse.Enabled = true; }
    }
}
