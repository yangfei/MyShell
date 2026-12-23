using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

// 用法: ApiDump <程序集名> [--nonpublic] [类型名匹配条件 ...]
// 列出程序集里导出的类型的公开成员（声明过的构造函数、属性、事件、方法）；带 --nonpublic 时连非公开成员与非公开类型一起列出。
Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0)
{
    Console.Error.WriteLine("用法: ApiDump <程序集名> [--nonpublic] [类型名匹配条件 ...]");
    return 2;
}
var assembly = Assembly.Load(args[0]);
bool nonPublic = args.Skip(1).FirstOrDefault() == "--nonpublic";
var filters = args.Skip(nonPublic ? 2 : 1).ToArray();
foreach (var type in (nonPublic ? assembly.GetTypes() : assembly.GetExportedTypes()).OrderBy(t => t.FullName, StringComparer.Ordinal))
{
    var full = type.FullName ?? type.Name;
    if (filters.Length > 0 && !filters.Any(f => Regex.IsMatch(full, f))) continue;
    Console.WriteLine($"{(type.IsPublic ? "" : "internal ")}{Modifier(type)}{Kind(type)} {full}{Base(type)}");
    var flags = (nonPublic ? BindingFlags.NonPublic : 0) | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    foreach (var ctor in type.GetConstructors(flags).OrderBy(c => c.GetParameters().Length))
        Console.WriteLine($"    {Visibility(ctor.IsPublic, ctor.IsAssembly, ctor.IsFamily, ctor.IsPrivate)}new({string.Join(", ", ctor.GetParameters().Select(p => $"{Pretty(p.ParameterType)} {p.Name}{(p.HasDefaultValue ? " = " + (p.DefaultValue ?? "null") : "")}"))})");
    foreach (var property in type.GetProperties(flags))
        Console.WriteLine($"    {Visibility(property.GetGetMethod(true) is { IsPublic: true }, property.GetGetMethod(true) is { IsAssembly: true }, property.GetGetMethod(true) is { IsFamily: true }, property.GetGetMethod(true) is { IsPrivate: true })}{(property.GetSetMethod(true) is { IsPublic: false, IsPrivate: false } ? "set:" : "")}{(property.GetGetMethod(true) is { IsVirtual: true, IsFinal: false } ? "virtual " : "")}{Pretty(property.PropertyType)} {property.Name} {{{(property.CanRead ? " get;" : "")}{(property.GetSetMethod() is { } s ? (s.IsPublic ? " set;" : " init;") : "")} }}");
    foreach (var e in type.GetEvents(flags))
        Console.WriteLine($"    event {Pretty(e.EventHandlerType!)} {e.Name}");
    foreach (var method in type.GetMethods(flags).Where(m => !m.IsSpecialName).OrderBy(m => m.Name))
        Console.WriteLine($"    {Visibility(method.IsPublic, method.IsAssembly, method.IsFamily, method.IsPrivate)}{Modifier(method)}{(method.IsAbstract ? "abstract " : method.IsVirtual ? (method.GetBaseDefinition().DeclaringType == method.DeclaringType ? "virtual " : "override ") : "")}{Pretty(method.ReturnType)} {method.Name}{Generic(method)}({string.Join(", ", method.GetParameters().Select(p => $"{(p.IsOut ? "out " : p.ParameterType.IsByRef ? "ref " : "")}{Pretty(p.ParameterType)} {p.Name}{(p.HasDefaultValue ? " = " + (p.DefaultValue ?? "null") : "")}"))})");
    Console.WriteLine();
}
return 0;

static string Visibility(bool isPublic, bool isAssembly, bool isFamily, bool isPrivate) => isPublic ? "" : isFamily && isAssembly ? "protected internal " : isFamily ? "protected " : isAssembly ? "internal " : isPrivate ? "private " : "?";

static string Modifier(MemberInfo m) => m switch { MethodBase b when b.IsStatic => "static ", PropertyInfo p when p.GetGetMethod() is { IsStatic: true } => "static ", EventInfo e when e.GetAddMethod() is { IsStatic: true } => "static ", FieldInfo f when f.IsStatic => "static ", _ => "" };
static string Kind(Type t) => t.IsInterface ? "interface" : t.IsEnum ? "enum" : t.IsValueType ? "struct" : t.IsAbstract && t.IsSealed ? "static class" : t.IsAbstract ? "abstract class" : "class";
static string Base(Type t)
{
    var names = new List<string>();
    if (t.BaseType is { } b && b != typeof(object) && b != typeof(ValueType)) names.Add(b.FullName ?? b.Name);
    names.AddRange(t.GetInterfaces().Select(i => i.FullName ?? i.Name));
    return names.Count > 0 ? " : " + string.Join(", ", names) : "";
}
static string Generic(MethodInfo m) => m.IsGenericMethod ? "<" + string.Join(", ", m.GetGenericArguments().Select(a => a.Name)) + ">" : "";
static string Pretty(Type t)
{
    if (t.IsGenericParameter) return t.Name;
    if (t.IsArray) return Pretty(t.GetElementType()!) + "[]";
    if (t.IsByRef) return Pretty(t.GetElementType()!) + "&";
    if (t.IsGenericType)
    {
        var name = (t.Namespace is { Length: > 0 } ? t.Namespace + "." : "") + t.Name.Split('`')[0];
        return name + "<" + string.Join(", ", t.GetGenericArguments().Select(Pretty)) + ">";
    }
    return (t.Namespace is { Length: > 0 } ? t.Namespace + "." : "") + t.Name;
}
