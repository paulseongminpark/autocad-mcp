using System.ComponentModel;
using System.Globalization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using static AutocadMcp.Engine.Ops.AssocNetworks;

namespace AutocadMcp.Engine.Ops;

static class Parameters
{
    const string ExpressionHelp = "formula such as 2*width+5; it may use the names of other parameters";

    public static AssocVariable Create(Job job, string name, string expression)
    {
        var variable = new AssocVariable();
        Post(job, variable);
        SetName(variable, name);
        SetExpression(variable, expression);
        return variable;
    }

    static void SetName(AssocVariable variable, string name)
    {
        var message = "";
        try
        {
            variable.ValidateNameAndExpression(name, "0", ref message);
            variable.SetName(name, true);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception e)
        {
            if (e.ErrorStatus == ErrorStatus.HandleExists) message = $"the name {name} is already taken";
            throw new OpError("SET_NAME_FAILED", message.Length > 0 ? message : e.Message, new { errorstatus = (int)e.ErrorStatus });
        }
    }

    static void SetExpression(AssocVariable variable, string expression)
    {
        var message = "";
        try { variable.SetExpression(expression, "", true, true, ref message, true); }
        catch (Autodesk.AutoCAD.Runtime.Exception e) { throw new OpError("SET_EXPRESSION_FAILED", message.Length > 0 ? message : e.Message, new { expression, expr_status = (int)e.ErrorStatus }); }
        ResultBuffer? value = null;
        variable.EvaluateExpression(ref value);
        variable.Value = value;
    }

    public static object? Read(AssocVariable variable) => variable.Value?.Cast<TypedValue>().FirstOrDefault().Value;

    public static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    static IEnumerable<AssocVariable> All(Job job) => OpenOrCreate(job).GetActions.Cast<ObjectId>().Select(id => job.Open<AssocAction>(id)).OfType<AssocVariable>();

    public static string FreeName(Job job, string prefix)
    {
        var taken = All(job).Select(v => v.Name.ToLowerInvariant()).ToHashSet();
        return Enumerable.Range(1, int.MaxValue).Select(i => $"{prefix}{i}").First(n => !taken.Contains(n));
    }

    [Op("define.parameter.variable", "Create a named parameter", Writes = true)]
    static object Variable(Job job, string name, [Description(ExpressionHelp)] string expression = "", [Description("used when expression is left out")] double? value = null)
    {
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required");
        if (expression.Length == 0) expression = Text(value ?? 0);
        var variable = Create(job, name, expression);
        return new { created = true, variable_handle = variable.Handle, name, expression, expr_status = 0, value = Read(variable), evaluated = AssocNetworks.Evaluate(job) };
    }

    [Op("define.parameter.merge", "Set the expression of a named parameter, creating the parameter when it is not there", Writes = true)]
    static object Merge(Job job, string name, [Description(ExpressionHelp)] string expression = "0")
    {
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required");
        if (expression.Length == 0) expression = "0";
        var found = All(job).FirstOrDefault(v => v.Name == name);
        if (found is not null)
        {
            found.UpgradeOpen();
            SetExpression(found, expression);
        }
        var variable = found ?? Create(job, name, expression);
        return new { merged = true, created = found is null, variable_handle = variable.Handle, name, expression, expr_status = 0, value = Read(variable), evaluated = AssocNetworks.Evaluate(job) };
    }

    [Op("inspect.parameter.evaluate", "Evaluate a formula with the parameters of the drawing, without storing it")]
    static object Evaluate(Job job, string expression)
    {
        if (expression.Length == 0) throw new OpError("MISSING_ARG", "expression is required");
        var (status, value, message) = AssocNative.Evaluate(expression, Find(job));
        return status == ErrorStatus.OK ? new { evaluated = true, expression, value } : new { evaluated = false, expression, errorstatus = (int)status, message };
    }

    [Op("inspect.constraint.dimensional.value", "Name, expression and current value of the parameter behind a dimensional constraint")]
    static object Value(Job job, [Also("handle")] string variableHandle)
    {
        var variable = job.Open<AssocVariable>(variableHandle, missing: "VARIABLE_NOT_FOUND");
        return new { variable_handle = variableHandle, name = variable.Name, expression = variable.Expression, value = Read(variable) };
    }
}
