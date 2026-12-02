using System;
using System.Reflection;

namespace UiShot
{
    /// <summary>
    /// 极简反射工具：给"演示态播种"用。
    /// <para>
    /// 截图工具只引用主程序、不修改它的代码；主程序里一些状态（设备连接标记、
    /// 页面内部的累计计数、日志入口）没有公开写入口，演示截图需要一个有数据的
    /// 界面，只能通过反射走它自己的处理路径。范围严格限定在本 harness 内，
    /// 不影响产线运行代码。
    /// </para>
    /// </summary>
    internal static class Reflect
    {
        private const BindingFlags All =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void SetField(object target, string name, object value)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            Type t = target.GetType();
            while (t != null)
            {
                FieldInfo f = t.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null)
                {
                    f.SetValue(target, value);
                    return;
                }
                t = t.BaseType;
            }
            throw new MissingFieldException(target.GetType().FullName, name);
        }

        public static object GetField(object target, string name)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            Type t = target.GetType();
            while (t != null)
            {
                FieldInfo f = t.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null) return f.GetValue(target);
                t = t.BaseType;
            }
            throw new MissingFieldException(target.GetType().FullName, name);
        }

        /// <summary>按名字 + 参数个数/类型调实例方法（私有方法也可）。</summary>
        public static object Call(object target, string name, params object[] args)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (args == null) args = new object[0];

            Type t = target.GetType();
            while (t != null)
            {
                MethodInfo[] methods = t.GetMethods(All | BindingFlags.DeclaredOnly);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (m.Name != name) continue;

                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length != args.Length) continue;

                    bool match = true;
                    for (int k = 0; k < ps.Length; k++)
                    {
                        if (args[k] == null)
                        {
                            if (ps[k].ParameterType.IsValueType) { match = false; break; }
                            continue;
                        }
                        if (!ps[k].ParameterType.IsInstanceOfType(args[k])) { match = false; break; }
                    }

                    if (match) return m.Invoke(target, args);
                }
                t = t.BaseType;
            }

            throw new MissingMethodException(target.GetType().FullName, name);
        }

        /// <summary>调 ViewModelBase.Raise(string)。</summary>
        public static void Raise(object vm, string propertyName)
        {
            Type t = vm.GetType();
            while (t != null)
            {
                MethodInfo m = t.GetMethod("Raise", All | BindingFlags.DeclaredOnly, null,
                    new[] { typeof(string) }, null);
                if (m != null)
                {
                    m.Invoke(vm, new object[] { propertyName });
                    return;
                }
                t = t.BaseType;
            }
            throw new MissingMethodException(vm.GetType().FullName, "Raise(string)");
        }

        /// <summary>调 ViewModelBase.RaiseAll(params string[])。</summary>
        public static void RaiseAll(object vm, params string[] propertyNames)
        {
            Type t = vm.GetType();
            while (t != null)
            {
                MethodInfo m = t.GetMethod("RaiseAll", All | BindingFlags.DeclaredOnly, null,
                    new[] { typeof(string[]) }, null);
                if (m != null)
                {
                    m.Invoke(vm, new object[] { propertyNames });
                    return;
                }
                t = t.BaseType;
            }
            throw new MissingMethodException(vm.GetType().FullName, "RaiseAll(string[])");
        }
    }
}
