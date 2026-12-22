using System.ComponentModel;
using System.Globalization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using static AutocadMcp.Engine.Ops.AssocNetworks;

namespace AutocadMcp.Engine.Ops;

static class Parameters
{
    const string ExpressionHelp = "formula such as 2*width+5; it may use the names of other parameters";

    static ObjectId Network(Job job, bool create) => Of(SymbolUtilityServices.GetBlockModelSpaceId(job.Db), create);

    public static AssocVariable Create(Job job, ObjectId network, string name, string expression)
    {
        var variable = new AssocVariable();
        Post(job, variable, network);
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

    static AssocVariable[] All(Job job, ObjectId network) =>
        [.. job.Open<AssocNetwork>(network).GetActions.Cast<ObjectId>().Select(a => job.Open<AssocAction>(a)).OfType<AssocVariable>()];

    public static string FreeName(Job job, ObjectId network, string prefix)
    {
        var taken = All(job, network).Select(v => v.Name.ToLowerInvariant()).ToHashSet();
        return Enumerable.Range(1, int.MaxValue).Select(i => $"{prefix}{i}").First(n => !taken.Contains(n));
    }

    [Op("define.parameter.variable", "Create a named parameter", Writes = true)]
    static object Variable(Job job, string name, [Description(ExpressionHelp)] string expression = "", [Description("used when expression is left out")] double? value = null)
    {
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required");
        if (expression.Length == 0) expression = Text(value ?? 0);
        var variable = Create(job, Network(job, true), name, expression);
        return new { created = true, variable_handle = variable.Handle, name, expression, expr_status = 0, value = Read(variable), evaluated = AssocNetworks.Evaluate(job, "EVALUATION_FAILED") };
    }

    [Op("define.parameter.merge", "Set the expression of a named parameter, creating the parameter when it is not there", Writes = true)]
    static object Merge(Job job, string name, [Description(ExpressionHelp + "; without it an existing parameter keeps its own and a new one is 0")] string expression = "")
    {
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required");
        var network = Network(job, true);
        var found = All(job, network).FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (expression.Length == 0) expression = found?.Expression ?? "0";
        else if (found is not null)
        {
            found.UpgradeOpen();
            SetExpression(found, expression);
        }
        var variable = found ?? Create(job, network, name, expression);
        return new { merged = true, created = found is null, variable_handle = variable.Handle, name, expression, expr_status = 0, value = Read(variable), evaluated = AssocNetworks.Evaluate(job, "EVALUATION_FAILED") };
    }

    [Op("inspect.parameter.evaluate", "Evaluate a formula with the parameters of the drawing, without storing it")]
    static object Evaluate(Job job, string expression)
    {
        if (expression.Length == 0) throw new OpError("MISSING_ARG", "expression is required");
        var (status, value, message) = AssocNative.Evaluate(expression, Network(job, false));
        return status == ErrorStatus.OK ? new { evaluated = true, expression, value } : new { evaluated = false, expression, errorstatus = (int)status, message };
    }

    [Op("inspect.constraint.dimensional.value", "Name, expression and current value of the parameter behind a dimensional constraint")]
    static object Value(Job job, [Also("handle")] string variableHandle)
    {
        var variable = job.Open<AssocVariable>(variableHandle, missing: "VARIABLE_NOT_FOUND");
        return new { variable_handle = variableHandle, name = variable.Name, expression = variable.Expression, value = Read(variable) };
    }
}
