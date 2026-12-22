using Xunit.Abstractions;
using Xunit.Sdk;

namespace ByteCommander.Core.Tests;

/// <summary>
/// Класу потрібна змінна середовища (і ключі в ній). Без них <see cref="VfsFactAttribute"/> і
/// <see cref="VfsTheoryAttribute"/> позначають тести пропущеними — зокрема успадковані з contract-набору.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class VfsRequiresAttribute(string variable, params string[] keys) : Attribute
{
    public string Variable { get; } = variable;
    public string[] Keys { get; } = keys;

    internal static string? Missing(ITestMethod method)
    {
        if (method.Method.GetCustomAttributes(typeof(VfsExactNamesAttribute).AssemblyQualifiedName).Any()
            && method.TestClass.Class.GetCustomAttributes(typeof(VfsInexactNamesAttribute).AssemblyQualifiedName).Any())
            return "Формат LIST не передає такі імена однозначно.";
        if (method.Method.GetCustomAttributes(typeof(VfsNeedsLinksAttribute).AssemblyQualifiedName).Any()
            && method.TestClass.Class.GetCustomAttributes(typeof(VfsNoLinksAttribute).AssemblyQualifiedName).Any())
            return "Протокол не показує символьних посилань.";
        if (method.Method.GetCustomAttributes(typeof(VfsNeedsFileLinksAttribute).AssemblyQualifiedName).Any()
            && method.TestClass.Class.GetCustomAttributes(typeof(VfsLocalLinksAttribute).AssemblyQualifiedName).Any()
            && !VfsLocalLinksAttribute.Allowed)
            return "Windows не дозволяє цьому користувачеві створювати символьні посилання.";
        if (method.Method.GetCustomAttributes(typeof(VfsNeedsTimeAttribute).AssemblyQualifiedName).Any()
            && method.TestClass.Class.GetCustomAttributes(typeof(VfsNoTimeAttribute).AssemblyQualifiedName).Any())
            return "Протокол не дає встановити час зміни.";
        foreach (var attribute in method.TestClass.Class.GetCustomAttributes(typeof(VfsRequiresAttribute).AssemblyQualifiedName))
        {
            var arguments = attribute.GetConstructorArguments().ToArray();
            var variable = (string)arguments[0];
            var text = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(text)) return $"Задайте {variable}, щоб запустити живі тести.";
            var present = text.Split(';').Select(p => p.Split('=')[0].Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var key in (string[])arguments[1])
                if (!present.Contains(key)) return $"У {variable} немає «{key}».";
        }
        return null;
    }
}

/// <summary>Тест про імена, які передає лише протокол із машинним переліком (MLSD, SFTP).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class VfsExactNamesAttribute : Attribute;

/// <summary>Сервер стенда віддає лише LIST: тести <see cref="VfsExactNamesAttribute"/> пропускаються.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class VfsInexactNamesAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method)]
public sealed class VfsNeedsLinksAttribute : Attribute;

[AttributeUsage(AttributeTargets.Class)]
public sealed class VfsNoLinksAttribute : Attribute;

/// <summary>Потрібне посилання на файл або в нікуди: у Windows це лише символьне, junction не підходить.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class VfsNeedsFileLinksAttribute : Attribute;

/// <summary>Посилання створює сама система: у Windows символьні потребують режиму розробника або прав адміністратора.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class VfsLocalLinksAttribute : Attribute
{
    static readonly Lazy<bool> allowed = new(() =>
    {
        var link = Path.Combine(Path.GetTempPath(), "bc-link-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.CreateSymbolicLink(link, "nowhere");
            File.Delete(link);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    });

    public static bool Allowed => allowed.Value;
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class VfsNeedsTimeAttribute : Attribute;

[AttributeUsage(AttributeTargets.Class)]
public sealed class VfsNoTimeAttribute : Attribute;

[XunitTestCaseDiscoverer("ByteCommander.Core.Tests.VfsFactDiscoverer", "ByteCommander.Core.Tests")]
public sealed class VfsFactAttribute : FactAttribute;

[XunitTestCaseDiscoverer("ByteCommander.Core.Tests.VfsTheoryDiscoverer", "ByteCommander.Core.Tests")]
public sealed class VfsTheoryAttribute : TheoryAttribute;

public sealed class VfsFactDiscoverer(IMessageSink sink) : FactDiscoverer(sink)
{
    public override IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions options, ITestMethod method, IAttributeInfo attribute) =>
        VfsRequiresAttribute.Missing(method) is { } reason
            ? [new XunitSkippedDataRowTestCase(DiagnosticMessageSink, options.MethodDisplayOrDefault(), options.MethodDisplayOptionsOrDefault(), method, reason)]
            : base.Discover(options, method, attribute);
}

public sealed class VfsTheoryDiscoverer(IMessageSink sink) : TheoryDiscoverer(sink)
{
    public override IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions options, ITestMethod method, IAttributeInfo attribute) =>
        VfsRequiresAttribute.Missing(method) is { } reason
            ? [new XunitSkippedDataRowTestCase(DiagnosticMessageSink, options.MethodDisplayOrDefault(), options.MethodDisplayOptionsOrDefault(), method, reason)]
            : base.Discover(options, method, attribute);
}
