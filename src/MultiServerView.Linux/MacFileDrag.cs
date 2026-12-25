using System.Runtime.InteropServices;
using MultiServerView.Host;

namespace MultiServerView.Linux;

/// <summary>
/// Dragging files between the window and Finder (or another program). Server files are "file promises": Finder says where it
/// wants a file after the drop, and only then it is downloaded. Everything except the downloads runs on the window thread.
/// </summary>
internal static class MacFileDrag
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NSPoint { public double X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NSRect { public double X, Y, Width, Height; }

    private sealed class Session
    {
        public required FileDrag Drag;
        public required IntPtr Window, View;
        public required TaskCompletionSource<FileDragResult> Ended;
        public readonly Dictionary<IntPtr, FileDragItem> Items = new();
    }

    private const ulong LeftMouseUp = 2, LeftMouseDragged = 6, OperationNone = 0, OperationCopy = 1, OutsideApplication = 0;

    private static readonly object Gate = new();
    private static readonly List<Session> Sessions = new();
    private static IntPtr _delegate, _queue;

    public static void Start(FileDrag drag, TaskCompletionSource<FileDragResult> ended)
    {
        var app = Send(Class("NSApplication"), "sharedApplication");
        var window = Send(app, "keyWindow");
        if (window == IntPtr.Zero) window = Send(app, "mainWindow");
        if (window == IntPtr.Zero || (SendULong(Class("NSEvent"), "pressedMouseButtons") & 1) == 0)
        {
            ended.TrySetResult(new FileDragResult());
            return;
        }
        Prepare();

        var view = Send(window, "contentView");
        var session = new Session { Drag = drag, Window = window, View = view, Ended = ended };
        var mouse = SendPoint(window, "mouseLocationOutsideOfEventStream");
        var at = ConvertPoint(view, Sel("convertPoint:fromView:"), mouse, IntPtr.Zero);

        var dragged = Send(Class("NSMutableArray"), "array");
        for (var i = 0; i < drag.Items.Count; i++)
        {
            var item = drag.Items[i];
            IntPtr writer;
            if (drag.IsLocal) writer = Send(Class("NSURL"), "fileURLWithPath:", Text(item.Path));
            else
            {
                writer = Send(Send(Class("NSFilePromiseProvider"), "alloc"), "initWithFileType:delegate:", Text(item.IsDir ? "public.folder" : "public.data"), _delegate);
                Send(writer, "autorelease");
                session.Items[writer] = item;
            }
            var entry = Send(Send(Send(Class("NSDraggingItem"), "alloc"), "initWithPasteboardWriter:", writer), "autorelease");
            var shift = Math.Min(i, 4) * 4;
            SetFrame(entry, Sel("setDraggingFrame:contents:"), new NSRect { X = at.X - 16 + shift, Y = at.Y - 16 + shift, Width = 32, Height = 32 }, Icon(item));
            Send(dragged, "addObject:", entry);
        }

        // the drag needs the mouse event it starts with; the one of the page is already over
        var start = Mouse(window, LeftMouseDragged, mouse);

        lock (Gate)
        {
            // the promises of the drag before stay valid while its files are still being downloaded
            if (Sessions.Count > 8) Sessions.RemoveAt(0);
            Sessions.Add(session);
        }
        var running = Send(view, "beginDraggingSessionWithItems:event:source:", dragged, start, _delegate);
        if (running == IntPtr.Zero) ended.TrySetResult(new FileDragResult());
        else SendBool(running, Sel("setAnimatesToStartingPositionsOnCancelOrFail:"), false);
    }

    /// <summary>Paths of the last files that were dropped on the window.</summary>
    public static IReadOnlyList<string> Dropped()
    {
        var board = Send(Class("NSPasteboard"), "pasteboardWithName:", Text("Apple CFPasteboard drag"));
        var classes = Send(Class("NSArray"), "arrayWithObject:", Class("NSURL"));
        var filesOnly = Send(Class("NSDictionary"), "dictionaryWithObject:forKey:", SendBoolArgument(Class("NSNumber"), Sel("numberWithBool:"), true), Text("NSPasteboardURLReadingFileURLsOnlyKey"));
        var urls = Send(board, "readObjectsForClasses:options:", classes, filesOnly);
        var paths = new List<string>();
        for (ulong i = 0, count = urls == IntPtr.Zero ? 0 : SendULong(urls, "count"); i < count; i++)
            if (Read(Send(Send(urls, "objectAtIndex:", (IntPtr)i), "path")) is { Length: > 0 } path) paths.Add(path);
        return paths;
    }

    private static IntPtr Mouse(IntPtr window, ulong type, NSPoint at) =>
        MouseEvent(Class("NSEvent"), Sel("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"),
            type, at, 0, SendDouble(Send(Class("NSProcessInfo"), "processInfo"), "systemUptime"), Send(window, "windowNumber"), IntPtr.Zero, 0, 1, type == LeftMouseUp ? 0f : 1f);

    private static IntPtr Icon(FileDragItem item)
    {
        if (item.IsDir) return Send(Class("NSImage"), "imageNamed:", Text("NSFolder"));
        return Send(Send(Class("NSWorkspace"), "sharedWorkspace"), "iconForFileType:", Text(Path.GetExtension(item.Name).TrimStart('.')));
    }

    private static Session? Current()
    {
        lock (Gate) return Sessions.LastOrDefault();
    }

    private static (double X, double Y, bool Inside) PagePoint(Session session, NSPoint screen)
    {
        var inWindow = ConvertPoint(session.Window, Sel("convertPointFromScreen:"), screen);
        var p = ConvertPoint(session.View, Sel("convertPoint:fromView:"), inWindow, IntPtr.Zero);
        var bounds = Bounds(session.View);
        var y = SendBool(session.View, Sel("isFlipped")) ? p.Y : bounds.Height - p.Y;
        return (p.X, y, p.X >= 0 && y >= 0 && p.X < bounds.Width && y < bounds.Height);
    }

    // ------------------------------------------------------------------ The object AppKit asks
    private delegate ulong AllowedOperations(IntPtr self, IntPtr sel, IntPtr session, long context);
    private delegate void MovedTo(IntPtr self, IntPtr sel, IntPtr session, NSPoint point);
    private delegate void EndedAt(IntPtr self, IntPtr sel, IntPtr session, NSPoint point, ulong operation);
    private delegate IntPtr FileName(IntPtr self, IntPtr sel, IntPtr provider, IntPtr type);
    private delegate void WritePromise(IntPtr self, IntPtr sel, IntPtr provider, IntPtr url, IntPtr completion);
    private delegate IntPtr Queue(IntPtr self, IntPtr sel, IntPtr provider);
    private delegate void Completion(IntPtr block, IntPtr error);

    // native code keeps the pointers, so the delegates must never be collected
    private static readonly AllowedOperations OnAllowed = (_, _, _, context) => context == (long)OutsideApplication ? OperationCopy : OperationNone;

    private static readonly MovedTo OnMoved = (_, _, _, point) =>
    {
        if (Current() is not { } session) return;
        var (x, y, inside) = PagePoint(session, point);
        session.Drag.Moved(x, y, inside);
    };

    private static readonly EndedAt OnEnded = (_, _, _, point, operation) =>
    {
        if (Current() is not { } session) return;
        // The drag has kept the release of the button from the page. Without it the page ignores the next press.
        Send(session.Window, "sendEvent:", Mouse(session.Window, LeftMouseUp, new NSPoint { X = -1, Y = -1 }));
        var (x, y, inside) = PagePoint(session, point);
        var escape = KeyDown(0, 53);
        session.Ended.TrySetResult(operation == OperationNone && inside && !escape ? new FileDragResult(true, x, y) : new FileDragResult());
    };

    private static readonly FileName OnFileName = (_, _, provider, _) => Text(Find(provider)?.Item.Name ?? "file");

    private static readonly Queue OnQueue = (_, _, _) => _queue;

    private static readonly WritePromise OnWrite = (_, _, provider, url, completion) =>
    {
        var error = IntPtr.Zero;
        try
        {
            var found = Find(provider) ?? throw new InvalidOperationException("The file is no longer available.");
            var target = Read(Send(url, "path")) ?? throw new InvalidOperationException("No target folder.");
            found.Session.Drag.DownloadToAsync(found.Item, target).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            var info = Send(Class("NSDictionary"), "dictionaryWithObject:forKey:", Text(ex.Message), Text("NSLocalizedDescription"));
            error = Send(Class("NSError"), "errorWithDomain:code:userInfo:", Text("MultiServerView"), 1, info);
        }
        // a block: the function pointer comes after isa, flags and a reserved field
        Marshal.GetDelegateForFunctionPointer<Completion>(Marshal.ReadIntPtr(completion, 16))(completion, error);
    };

    private static (Session Session, FileDragItem Item)? Find(IntPtr provider)
    {
        lock (Gate)
            for (var i = Sessions.Count - 1; i >= 0; i--)
                if (Sessions[i].Items.TryGetValue(provider, out var item)) return (Sessions[i], item);
        return null;
    }

    private static void Prepare()
    {
        if (_delegate != IntPtr.Zero) return;
        var type = objc_allocateClassPair(Class("NSObject"), "MSVFileDrag", 0);
        void Add(string selector, Delegate method, string types) => class_addMethod(type, Sel(selector), Marshal.GetFunctionPointerForDelegate(method), types);
        Add("draggingSession:sourceOperationMaskForDraggingContext:", OnAllowed, "Q@:@q");
        Add("draggingSession:movedToPoint:", OnMoved, "v@:@{CGPoint=dd}");
        Add("draggingSession:endedAtPoint:operation:", OnEnded, "v@:@{CGPoint=dd}Q");
        Add("filePromiseProvider:fileNameForType:", OnFileName, "@@:@@");
        Add("filePromiseProvider:writePromiseToURL:completionHandler:", OnWrite, "v@:@@@?");
        Add("operationQueueForFilePromiseProvider:", OnQueue, "@@:@");
        foreach (var name in new[] { "NSDraggingSource", "NSFilePromiseProviderDelegate" })
            if (objc_getProtocol(name) is var protocol && protocol != IntPtr.Zero) class_addProtocol(type, protocol);
        objc_registerClassPair(type);
        _delegate = Send(Send(type, "alloc"), "init");
        _queue = Send(Send(Class("NSOperationQueue"), "alloc"), "init");
    }

    // ------------------------------------------------------------------ Objective-C
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    private static IntPtr Class(string name) => objc_getClass(name);
    private static IntPtr Sel(string name) => sel_registerName(name);
    private static IntPtr Text(string value)
    {
        var bytes = Marshal.StringToCoTaskMemUTF8(value);
        try { return Send(Class("NSString"), "stringWithUTF8String:", bytes); }
        finally { Marshal.FreeCoTaskMem(bytes); }
    }

    private static string? Read(IntPtr text) => text == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Send(text, "UTF8String"));

    private static NSRect Bounds(IntPtr view)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return RectArm(view, Sel("bounds"));
        RectIntel(out var rect, view, Sel("bounds"));
        return rect;
    }

    private static IntPtr Send(IntPtr target, string selector) => Msg(target, Sel(selector));
    private static IntPtr Send(IntPtr target, string selector, IntPtr a) => Msg(target, Sel(selector), a);
    private static IntPtr Send(IntPtr target, string selector, IntPtr a, IntPtr b) => Msg(target, Sel(selector), a, b);
    private static IntPtr Send(IntPtr target, string selector, IntPtr a, IntPtr b, IntPtr c) => Msg(target, Sel(selector), a, b, c);
    private static ulong SendULong(IntPtr target, string selector) => (ulong)Msg(target, Sel(selector));
    private static double SendDouble(IntPtr target, string selector) => MsgDouble(target, Sel(selector));
    private static NSPoint SendPoint(IntPtr target, string selector) => MsgPoint(target, Sel(selector));

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr objc_getProtocol(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC)] private static extern IntPtr objc_allocateClassPair(IntPtr super, string name, nint extra);
    [DllImport(ObjC)] private static extern void objc_registerClassPair(IntPtr type);
    [DllImport(ObjC)] private static extern byte class_addMethod(IntPtr type, IntPtr selector, IntPtr method, string types);
    [DllImport(ObjC)] private static extern byte class_addProtocol(IntPtr type, IntPtr protocol);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr target, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr target, IntPtr selector, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr target, IntPtr selector, IntPtr a, IntPtr b);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr target, IntPtr selector, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern double MsgDouble(IntPtr target, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern NSPoint MsgPoint(IntPtr target, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern NSPoint ConvertPoint(IntPtr target, IntPtr selector, NSPoint point);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern NSPoint ConvertPoint(IntPtr target, IntPtr selector, NSPoint point, IntPtr view);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetFrame(IntPtr target, IntPtr selector, NSRect frame, IntPtr contents);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SendBool(IntPtr target, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendBool(IntPtr target, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendBoolArgument(IntPtr target, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern NSRect RectArm(IntPtr target, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void RectIntel(out NSRect result, IntPtr target, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MouseEvent(IntPtr target, IntPtr selector, ulong type, NSPoint location, ulong modifiers, double timestamp, IntPtr window, IntPtr context, long number, long clicks, float pressure);

    [DllImport("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices", EntryPoint = "CGEventSourceKeyState")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool KeyDown(int state, ushort key);
}
