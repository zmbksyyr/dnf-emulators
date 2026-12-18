using System.Reflection;

namespace PvfLib
{
    public static class CloneFix
    {
        private static readonly MethodInfo _memberwiseClone =
            typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

        public static T _003CClone_003E_0024<T>(this T self)
        {
            if (self is null)
            {
                return default!;
            }
            return (T)_memberwiseClone.Invoke(self, null)!;
        }
    }
}
