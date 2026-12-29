using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiServerView.App;

/// <summary>Self-test with real mouse movements: files between the SFTP view and Explorer, in both directions.</summary>
public sealed partial class MainForm
{
    private async Task SmokeDragAsync(string serverId)
    {
        const string session = "smoke-drag";
        var before = Bounds;
        var target = Path.Combine(_smokeDir!, "drag-target");
        var source = Path.Combine(_smokeDir!, "drag-source");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(Path.Combine(source, "box"));
        Directory.CreateDirectory(Path.Combine(source, "parcel"));
        File.WriteAllText(Path.Combine(source, "small.txt"), "dragged out");
        File.WriteAllText(Path.Combine(source, "parcel", "inside.txt"), "in a folder");
        File.WriteAllBytes(Path.Combine(source, "big.bin"), new byte[600_000_000]);
        IntPtr explorer = IntPtr.Zero;
        try
        {
            var home = (await Call("sftp.open", new { sessionId = session, serverId })).GetProperty("home").GetString()!;
            var remote = home.TrimEnd('/') + "/msv-drag";
            await Call("sftp.mkdir", new { sessionId = session, path = remote });
            await Call("sftp.upload", new { sessionId = session, transferId = "d1", localPaths = new[] { "box", "parcel", "small.txt", "big.bin" }.Select(n => Path.Combine(source, n)).ToArray(), remoteDir = remote });
            const string right = "document.querySelector('[data-side=remote]')";
            string Row(string name) => $"[...{right}.querySelectorAll('.file-row')].find(r => r.querySelector('.f-name').textContent === '{name}')";
            await Js($"{right}.querySelector('[aria-label=Refresh]').click()");
            await WaitFor(Row("msv-drag"));
            await Js($"{Row("msv-drag")}.dispatchEvent(new MouseEvent('dblclick', {{ bubbles: true }}))");
            if (!await WaitFor(Row("small.txt")))
            {
                Check("Drag: folder is open", false);
                return;
            }

            // the server pane of this window on the left half of the screen, Explorer on the right half
            var screen = Screen.PrimaryScreen!.WorkingArea;
            Bounds = new Rectangle(-480, 0, 960, 620);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = false });
            for (var i = 0; i < 60 && explorer == IntPtr.Zero; i++)
            {
                await Task.Delay(500);
                explorer = FindExplorer("drag-target");
            }
            Check("Drag: Explorer window", explorer != IntPtr.Zero);
            if (explorer == IntPtr.Zero) return;
            await Task.Delay(2000);
            SetWindowPos(explorer, IntPtr.Zero, 490, 0, screen.Width - 490, 620, 0);
            BringToFront();
            Activate();
            await Task.Delay(1500);
            var drop = new Point(490 + (screen.Width - 490) * 3 / 4, 480);

            async Task<Point> At(string element)
            {
                var r = System.Text.Json.JsonDocument.Parse(await Js($"(() => {{ const r = ({element}).getBoundingClientRect(); return [r.left + 60, r.top + r.height / 2]; }})()")).RootElement;
                var scale = DeviceDpi / 96.0;
                return _web.PointToScreen(new Point((int)(r[0].GetDouble() * scale), (int)(r[1].GetDouble() * scale)));
            }
            async Task<bool> Until(Func<bool> done, int seconds)
            {
                for (var i = 0; i < seconds * 10 && !done(); i++) await Task.Delay(100);
                return done();
            }
            bool Arrived(string name, long size) => File.Exists(Path.Combine(target, name)) && new FileInfo(Path.Combine(target, name)).Length == size;
            string LastHandover() { lock (_tap) return _tap.LastOrDefault(t => t.Contains("sftp.handover")) ?? "nothing handed over"; }
            int Handed(string state) { lock (_tap) return _tap.Count(t => t.Contains("sftp.handover") && t.Contains($"\"{state}\"")); }

            await Mouse(await At(Row("small.txt")), drop, release: false);
            await Task.Delay(1500);
            DesktopShot("08-drag-explorer.png");
            Check("Drag: moving over Explorer does not download anything", Handed("running") == 0);
            MouseUp();
            Check("Drag: a file arrives in Explorer", await Until(() => Arrived("small.txt", 11), 20));

            await Mouse(await At(Row("parcel")), drop);
            Check("Drag: a folder arrives in Explorer", await Until(() => File.Exists(Path.Combine(target, "parcel", "inside.txt")), 20));

            // Explorer takes the focus shortly after a drop, when the next drag may just begin
            Activate();
            await Mouse(await At(Row("box")), drop, pressed: () => SetForegroundWindow(explorer));
            Check("Drag: goes on when Explorer takes the focus", await Until(() => Directory.Exists(Path.Combine(target, "box")), 20), LastHandover());

            // a second thread measures how long this window and the target take to answer while the file is downloaded
            async Task BigFile(string to, IntPtr window, int before)
            {
                using var stop = new CancellationTokenSource();
                var probe = Task.Run(async () =>
                {
                    long own = 0, other = 0;
                    var samples = 0;
                    while (!stop.IsCancellationRequested)
                    {
                        if (Handed("running") > before && Handed("done") <= before)
                        {
                            samples++;
                            var time = Stopwatch.StartNew();
                            Invoke(() => { });
                            own = Math.Max(own, time.ElapsedMilliseconds);
                            time.Restart();
                            SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 2, 5000, out _);
                            other = Math.Max(other, time.ElapsedMilliseconds);
                        }
                        await Task.Delay(20);
                    }
                    return (own, other, samples);
                });
                await Mouse(await At(Row("big.bin")), drop);
                Check($"Drag: a big file arrives in {to}", await Until(() => Arrived("big.bin", 600_000_000), 90), LastHandover());
                stop.Cancel();
                var (slowest, slowestOther, count) = await probe;
                Check($"Drag: {to} and this window answer during the download", count > 5 && slowest < 1000 && slowestOther < 1000, $"{count} samples, this window at most {slowest} ms, {to} {slowestOther} ms");
            }
            await BigFile("Explorer", explorer, Handed("running"));
            DesktopShot("09-drag-done.png");

            // out of the window and back onto a folder of the same pane
            Activate();
            await Mouse(await At(Row("small.txt")), drop, release: false);
            await Mouse(null, await At(Row("box")), release: false);
            await Task.Delay(500);
            DesktopShot("10-drag-back.png");
            MouseUp();
            Check("Drag: out and back into a folder moves the file there", await WaitFor($"!({Row("small.txt")})", 10));

            // a program that reads the files right in the drop, unlike Explorer
            File.Delete(Path.Combine(target, "big.bin"));
            var script = "Add-Type -AssemblyName System.Windows.Forms; $f = New-Object Windows.Forms.Form; $f.Text = 'msv-target'; $f.TopMost = $true; $f.StartPosition = 'Manual'; $f.SetBounds(500, 300, 500, 300); $f.AllowDrop = $true; "
                + "$f.Add_DragEnter({ $_.Effect = 'Copy' }); $f.Add_DragDrop({ foreach ($p in $_.Data.GetData('FileDrop')) { Copy-Item $p '" + target + "' } }); [void]$f.ShowDialog()";
            using (var program = Process.Start(new ProcessStartInfo("powershell.exe", new[] { "-NoProfile", "-STA", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) { UseShellExecute = false, CreateNoWindow = true })!)
            {
                try
                {
                    var window = IntPtr.Zero;
                    await Until(() => (window = FindWindow(null, "msv-target")) != IntPtr.Zero, 30);
                    await Task.Delay(1000);
                    await BigFile("another program", window, Handed("running"));
                }
                finally
                {
                    program.Kill();
                }
            }

            using (var other = new Form { FormBorderStyle = FormBorderStyle.FixedToolWindow, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(600, 100, 300, 200), TopMost = true, Text = "source" })
            {
                other.MouseDown += (_, _) => other.DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { Path.Combine(source, "small.txt"), Path.Combine(source, "parcel", "inside.txt"), Path.Combine(target, "parcel") }), DragDropEffects.Copy);
                other.Show();
                await Call("sftp.delete", new { sessionId = session, path = remote + "/parcel" });
                await Js($"{right}.querySelector('[aria-label=Refresh]').click()");
                await Task.Delay(800);
                var list = await At($"{right}.querySelector('.file-list')");
                await Mouse(other.PointToScreen(new Point(100, 80)), new Point(list.X + 100, list.Y + 60), release: false);
                await Task.Delay(700);
                DesktopShot("11-drag-in.png");
                MouseUp();
                Check("Drag: files and folders of another program are uploaded", await WaitFor($"({Row("small.txt")}) && ({Row("inside.txt")}) && ({Row("parcel")})", 20));
            }
            await Shot("12-sftp-after-drag.png");
            await Call("sftp.delete", new { sessionId = session, path = remote });
        }
        catch (Exception ex)
        {
            Check("Drag test", false, ex.Message);
        }
        finally
        {
            MouseUp();
            if (explorer != IntPtr.Zero) PostMessage(explorer, 0x0010, IntPtr.Zero, IntPtr.Zero);
            Bounds = before;
            File.Delete(Path.Combine(source, "big.bin"));
            File.Delete(Path.Combine(target, "big.bin"));
            await Call("sftp.close", new { sessionId = session });
        }
    }

    /// <summary>Presses the button at "from" (null = it is still pressed) and moves to "to" in small steps, like a hand.</summary>
    private static Task Mouse(Point? from, Point to, bool release = true, Action? pressed = null) => Task.Run(async () =>
    {
        if (from is { } start)
        {
            MoveMouse(start);
            await Task.Delay(300);
            mouse_event(LeftDown, 0, 0, 0, 0);
            await Task.Delay(150);
            pressed?.Invoke();
            await Task.Delay(50);
        }
        var begin = from ?? Cursor.Position;
        for (var i = 1; i <= 40; i++)
        {
            MoveMouse(new Point(begin.X + (to.X - begin.X) * i / 40, begin.Y + (to.Y - begin.Y) * i / 40));
            await Task.Delay(20);
        }
        await Task.Delay(300);
        if (release) MouseUp();
    });

    private static void MoveMouse(Point p)
    {
        var screen = Screen.PrimaryScreen!.Bounds;
        mouse_event(Moved | Absolute, (p.X * 65536 + screen.Width - 1) / screen.Width, (p.Y * 65536 + screen.Height - 1) / screen.Height, 0, 0);
    }

    private static new void MouseUp() => mouse_event(LeftUp, 0, 0, 0, 0);

    private static IntPtr FindExplorer(string title)
    {
        var found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            var name = new StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            if (name.ToString() != "CabinetWClass") return true;
            GetWindowText(hwnd, name, name.Capacity);
            if (name.ToString().Contains(title)) found = hwnd;
            return found == IntPtr.Zero;
        }, IntPtr.Zero);
        return found;
    }

    private const uint Moved = 0x1, LeftDown = 0x2, LeftUp = 0x4, Absolute = 0x8000;

    private delegate bool WindowProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int x, int y, uint data, nuint extra);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int length);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int length);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? type, string title);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
}
