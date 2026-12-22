using System.ComponentModel;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

static class Input
{
    internal const string Execute = "true asks the user in a full AutoCAD window and waits; false only returns the contract";
    const string From = "Base point the rubber band starts from";
    static (int Bits, string Keywords)? limits;

    [DllImport("accore.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    static extern int acedInitGet(int bits, string keywords);

    internal static Document Document => Application.DocumentManager.MdiActiveDocument;

    internal static Editor Attended(Job job) => job.Host == "full_autocad" ? Document.Editor
        : throw new OpError("HOST_UNAVAILABLE", $"a person must answer in a full AutoCAD window; host_mode={job.Host}");

    internal static string Name(PromptStatus status) => (int)status switch
    {
        5100 => "RTNORM", 5000 => "RTNONE", -5001 => "RTERROR", -5002 => "RTCAN", -5003 => "RTREJ", -5005 => "RTKWORD", _ => "UNKNOWN"
    };

    internal static object Named(object answer) => new Dictionary<string, object?>().With(answer);

    [Op("prompt.print", "Write text to the command line")]
    static object Print(Job job, string text = "AutocadMcp prompt.print")
    {
        Document.Editor.WriteMessage($"\n{text}\n");
        return Named(new { text, acedPrompt_status = (int)PromptStatus.OK, printed = true });
    }

    [Op("prompt.alert", "Show a message box the user has to close")]
    static object Alert(Job job, string text = "AutocadMcp prompt.alert", [Description(Execute)] bool execute = false)
    {
        if (execute)
        {
            Attended(job);
            Application.ShowAlertDialog(text);
        }
        return Named(new { text, execute_requested = execute, acedAlert_status = (int)(execute ? PromptStatus.OK : PromptStatus.None), attended_editor_required = true });
    }

    [Op("input.initget.constrain", "Limit what the next input.get.* operation accepts")]
    static object InitGet(Job job,
        [Description("Sum of: 1 no empty answer, 2 no zero, 4 no negative, 8 ignore drawing limits, 32 dashed rubber band, 64 distance in 2D, 128 any text")] int bits = 0,
        [Description("Keywords separated by spaces")] string keywords = "Yes No",
        [Description("true applies the limits, false only returns the contract")] bool execute = false)
    {
        var status = execute ? acedInitGet(bits, keywords) : (int)PromptStatus.None;
        if (status == (int)PromptStatus.OK) limits = (bits, keywords);
        return Named(new { bits, keywords, execute_requested = execute, acedInitGet_status = status, applies_to_next_get = true });
    }

    [Op("input.get.point", "Ask the user for a point", Needs = Needs.Document)]
    static object Point(Job job, [Also("base"), Description(From)] Point3d? point = null, string prompt = "\nSpecify point: ", [Description(Execute)] bool execute = false) =>
        Ask(job, prompt, point, execute, editor => editor.GetPoint(Limited(new PromptPointOptions(prompt) { UseBasePoint = point is not null, BasePoint = point ?? default })));

    [Op("input.get.corner", "Ask the user for the opposite corner of a rectangle", Needs = Needs.Document)]
    static object Corner(Job job, [Also("base"), Description("First corner of the rectangle")] Point3d? point = null, string prompt = "\nSpecify opposite corner: ", [Description(Execute)] bool execute = false) =>
        Ask(job, prompt, point, execute, editor => editor.GetCorner(Limited(new PromptCornerOptions(prompt, point ?? default))));

    [Op("input.get.dist", "Ask the user for a distance", Needs = Needs.Document)]
    static object Distance(Job job, [Also("base"), Description(From)] Point3d? point = null, string prompt = "\nSpecify distance: ", [Description(Execute)] bool execute = false) =>
        Ask(job, prompt, point, execute, editor => editor.GetDistance(Limited(new PromptDistanceOptions(prompt) { UseBasePoint = point is not null, BasePoint = point ?? default })));

    [Op("input.get.angle", "Ask the user for an angle, answered in radians", Needs = Needs.Document)]
    static object Angle(Job job, [Also("base"), Description(From)] Point3d? point = null, string prompt = "\nSpecify angle: ", [Description(Execute)] bool execute = false) =>
        Ask(job, prompt, point, execute, editor => editor.GetAngle(Limited(new PromptAngleOptions(prompt) { UseBasePoint = point is not null, BasePoint = point ?? default })));

    [Op("input.get.int", "Ask the user for a whole number", Needs = Needs.Document)]
    static object Whole(Job job, string prompt = "\nEnter a whole number: ", [Description(Execute)] bool execute = false) =>
        Ask(job, prompt, null, execute, editor => editor.GetInteger(Limited(new PromptIntegerOptions(prompt))));

    [Op("input.get.real", "Ask the user for a number", Needs = Needs.Document)]
    static object Real(Job job, string prompt = "\nEnter a number: ", [Description(Execute)] bool execute = false) =>
        Ask(job, prompt, null, execute, editor => editor.GetDouble(Limited(new PromptDoubleOptions(prompt))));

    [Op("input.get.string", "Ask the user for text, spaces allowed", Needs = Needs.Document)]
    static object Text(Job job, string prompt = "\nEnter text: ", [Description(Execute)] bool execute = false) =>
        Ask(job, prompt, null, execute, editor => editor.GetString(new PromptStringOptions(prompt) { AllowSpaces = true }));

    [Op("input.get.keyword", "Ask the user to choose a keyword", Needs = Needs.Document)]
    static object Keyword(Job job, string prompt = "\nChoose an option: ", [Description("Keywords separated by spaces")] string keywords = "Yes No", [Description(Execute)] bool execute = false) =>
        Ask(job, prompt, null, execute, editor =>
        {
            limits = (limits?.Bits ?? 0, keywords);
            return editor.GetKeywords(Limited(new PromptKeywordOptions(prompt)));
        });

    internal static object Ask(Job job, string prompt, Point3d? from, bool execute, Func<Editor, PromptResult> ask)
    {
        var answer = execute ? ask(Attended(job)) : null;
        var status = answer?.Status ?? PromptStatus.None;
        var given = status == PromptStatus.OK;
        return new
        {
            prompt,
            execute_requested = execute,
            host_mode = job.Host,
            status_code = (int)status,
            status_name = Name(status),
            @base = from ?? default,
            point = given && answer is PromptPointResult p ? p.Value : from ?? default,
            real_value = given && answer is PromptDoubleResult d ? d.Value : 0,
            int_value = given && answer is PromptIntegerResult i ? i.Value : 0,
            string_value = answer?.StringResult ?? "",
            attended_editor_required = true
        };
    }

    static T Limited<T>(T options) where T : PromptOptions
    {
        var (bits, keywords) = limits ?? (0, "");
        limits = null;
        foreach (var word in keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries)) options.Keywords.Add(word);
        bool none = (bits & 1) == 0, zero = (bits & 2) == 0, negative = (bits & 4) == 0, dashed = (bits & 32) != 0, any = (bits & 128) != 0;
        switch (options)
        {
            case PromptCornerOptions o: (o.AllowNone, o.LimitsChecked, o.UseDashedLine, o.AllowArbitraryInput) = (none, (bits & 8) == 0, dashed, any); break;
            case PromptAngleOptions o: (o.AllowNone, o.AllowZero, o.UseDashedLine, o.AllowArbitraryInput) = (none, zero, dashed, any); break;
            case PromptKeywordOptions o: (o.AllowNone, o.AllowArbitraryInput) = (none, any); break;
            case PromptNumericalOptions o:
                (o.AllowNone, o.AllowZero, o.AllowNegative, o.AllowArbitraryInput) = (none, zero, negative, any);
                if (o is PromptDistanceOptions d) (d.UseDashedLine, d.Only2d) = (dashed, (bits & 64) != 0);
                break;
        }
        return options;
    }
}
