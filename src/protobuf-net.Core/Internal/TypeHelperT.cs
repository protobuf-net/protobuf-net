using System.Diagnostics.CodeAnalysis;
using ProtoBuf.Meta;
using ProtoBuf.Serializers;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace ProtoBuf.Internal
{
    internal static class TypeHelper
    {
        internal static string NormalizeName(this Type? type)
        {
            return type?.ToString() ?? "(null)";
            //if (type is null) return null;
            //if (type.IsEnum) return type.Name;

            //var nullable = Nullable.GetUnderlyingType(type);
            //if (nullable is object) return CSName(nullable) + "?";

            //if (!type.IsGenericType)
            //{
            //    return (Type.GetTypeCode(type)) switch
            //    {
            //        TypeCode.Boolean => "bool",
            //        TypeCode.Char => "char",
            //        TypeCode.SByte => "sbyte",
            //        TypeCode.Byte => "byte",
            //        TypeCode.Int16 => "short",
            //        TypeCode.UInt16 => "ushort",
            //        TypeCode.Int32 => "int",
            //        TypeCode.UInt32 => "uint",
            //        TypeCode.Int64 => "long",
            //        TypeCode.UInt64 => "ulong",
            //        TypeCode.Single => "float",
            //        TypeCode.Double => "double",
            //        TypeCode.Decimal => "decimal",
            //        TypeCode.String => "string",
            //        _ => type.Name,
            //    };
            //}

            //var withTicks = type.Name;
            //var index = withTicks.IndexOf('`');
            //if (index < 0) return type.Name;

            //var sb = new StringBuilder();
            //sb.Append(type.Name.Substring(0, index)).Append('<');
            //var args = type.GetGenericArguments();
            //for (int i = 0; i < args.Length; i++)
            //{
            //    if (i != 0) sb.Append(',');
            //    sb.Append(CSName(args[i]));
            //}
            //return sb.Append('>').ToString();
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0066:Convert switch statement to expression", Justification = "Readability")]
        internal static bool CanBePacked(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsEnum) return true;
            switch (Type.GetTypeCode(type))
            {
                case TypeCode.Double:
                case TypeCode.Single:
                case TypeCode.SByte:
                case TypeCode.Int16:
                case TypeCode.Int32:
                case TypeCode.Int64:
                case TypeCode.Byte:
                case TypeCode.UInt16:
                case TypeCode.UInt32:
                case TypeCode.UInt64:
                case TypeCode.Boolean:
                case TypeCode.Char:
                    return true;
            }
            return false;
        }
        internal static bool IsBytesLike(Type type)
        {
            if (type == typeof(byte[])) return true;
            if (type == typeof(Memory<byte>)) return true;
            if (type == typeof(ReadOnlyMemory<byte>)) return true;
            if (type == typeof(ArraySegment<byte>)) return true;
            return false;
        }

        [Obsolete("Prefer list provider")]
        /// <remarks>
        /// The out parameter is set only when this returns true, which is what
        /// <c>[NotNullWhen(true)]</c> says - without it every caller has to re-test a value the
        /// method's own contract already decided.
        /// </remarks>
        internal static bool ResolveUniqueEnumerableT(Type type, [NotNullWhen(true)] out Type? t)
        {
            static bool IsEnumerableT(Type type, [NotNullWhen(true)] out Type? t)
            {
                if (type.IsInterface && type.IsGenericType
                    && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    t = type.GetGenericArguments()[0];
                    return true;
                }
                t = null;
                return false;
            }

            if (type is null
                || type == typeof(string) || IsBytesLike(type) || type == typeof(object))
            {
                t = null; // don't need that kind of confusion
                return false;
            }
#if PLAT_DYNAMIC_ACCESS_ATTR
            // gap B48: this is the OLD list heuristic, kept only for the auxiliary flow and
            // TypeModel.CanSerialize - and everything it enables (TryDeserializeList,
            // CreateListInstance) needs dynamic code. Answering "not an enumerable" under AOT is
            // the honest reply there: what follows a `true` cannot run. It leaves the caller on the
            // path it already takes for anything unrecognised, which throws a type-specific error
            // rather than a misleading one.
            if (!RuntimeFeature.IsDynamicCodeSupported)
            {
                t = null;
                return false;
            }
#endif

            if (type.IsArray)
            {
                t = type.GetElementType(); // never null for an array; the test lets the compiler see it
                return t is not null && type == t.MakeArrayType(); // rules out multi-dimensional etc
            }

            bool haveMatch = false;
            t = null;
            try
            {
                if (IsEnumerableT(type, out t))
                    return true;

                foreach (var iType in type.GetInterfaces())
                {
                    if (IsEnumerableT(iType, out var tmp))
                    {
                        if (haveMatch && tmp != t)
                        {
                            haveMatch = false;
                            break;
                        }
                        else
                        {
                            haveMatch = true;
                            t = tmp;
                        }
                    }
                }
            }
            catch { }

            if (haveMatch && t is not null) return true; // haveMatch is only ever set alongside t

            // if it isn't a good fit; don't use "map"
            t = null;
            return false;
        }

        internal static object? CreateNonTrivialDefault(Type type)
        {
            if (type.IsValueType) return Activator.CreateInstance(Nullable.GetUnderlyingType(type) ?? type);
            if (type == typeof(string)) return "";
            if (type == typeof(byte[])) return Array.Empty<byte>();
            return null;
        }
    }

    /// <summary>
    /// The parts of <see cref="TypeHelper{T}"/> that demand CONSTRUCTION of <typeparamref name="T"/>,
    /// split out so the demand does not ride on the ubiquitous half.
    /// </summary>
    /// <remarks>
    /// <para>
    /// gap B48. <c>TypeHelper&lt;T&gt;</c> is touched by nearly every generic path -
    /// <c>ValueChecker</c>, <c>CanBeNull</c> and <c>IsReferenceType</c> alone account for two dozen
    /// call sites in the writer and reader - so its static constructor runs for essentially every
    /// <c>T</c>, whatever the emit mode. Two of its initialisers construct, and annotating the class
    /// to satisfy them took the native warning count from 5 to 25 because the demand propagated to
    /// every one of those consumers.
    /// </para>
    /// <para>
    /// Splitting them out means only the paths that actually construct - the null-wrapped read, and
    /// <c>SubTypeState&lt;T&gt;</c> - trigger the demanding initialiser.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// NOT annotated, and that was measured: adding <see cref="DynamicAccess.Activated"/> here
    /// pushes the demand onto the three consumers instead (<c>ReadWrapped&lt;T&gt;</c>,
    /// <c>SubTypeState&lt;T&gt;.Create</c>, <c>SubTypeState&lt;T&gt;.Cast</c>) and the count goes
    /// 5 → 7. The split is still worth having on its own: it took 10,752 bytes off the native
    /// binary by keeping the construction machinery out of the cctor that every generic path runs.
    /// </remarks>
    internal static class TypeHelperConstruct<T>
    {
        /// <summary>
        /// A default that is not null where one can be had - "we saw the wrapper, so do not hand
        /// back null". Note the only REFLECTIVE case is <c>Nullable&lt;TStruct&gt;</c>: a
        /// non-nullable value type never reaches it (its <c>Default</c> is already non-null),
        /// <c>string</c> and <c>byte[]</c> are constants, and any other reference type yields null.
        /// </summary>
        public static readonly Func<ISerializationContext, T> Factory = ctx => TypeModel.CreateInstance<T>(ctx, null);
    }

    /// <summary>
    /// The "we saw the wrapper, so do not hand back null" default, on its own so that reaching it
    /// is not a side-effect of wanting a factory.
    /// </summary>
    /// <remarks>
    /// gap B48, and Marc's observation: a hierarchy read wants <c>Factory</c> and has no interest
    /// in this - they were coupled only by sharing a static constructor, so
    /// <c>SubTypeState&lt;T&gt;.Create</c> was constructing a wrapper default for every contract in
    /// every hierarchy. Separating them means only the null-wrapped read pays.
    /// </remarks>
    internal static class TypeHelperWrappedDefault<T>
    {
        // null for any reference type other than string and byte[] - see CreateNonTrivialDefault
        public static readonly T? NonTrivialDefault
            = TypeHelper<T>.Default ?? (T?)TypeHelper.CreateNonTrivialDefault(typeof(T));
    }

    // gap B48: do NOT annotate this class's T. It was tried with the narrowest useful demand
    // (Activated) to satisfy the Factory lambda below, and it went 5 warnings -> 25: TypeHelper<T>
    // is consumed by nearly every generic path, so a class-level demand propagates to all of them.
    // The lambda's own IL2091 is the cheaper thing to live with.
    internal static class TypeHelper<T>
    {
        public static readonly bool IsReferenceType = !typeof(T).IsValueType;

        public static readonly bool CanBeNull = default(T) is null;

        public static readonly IValueChecker<T> ValueChecker =
            SerializerCache<PrimaryTypeProvider>.InstanceField as IValueChecker<T>
            ?? ReferenceValueChecker.Instance as IValueChecker<T>
            // Anything reaching here is a value type: a reference type was taken by the checker
            // above, since IValueChecker<in T> is contravariant. So this is either a plain struct -
            // always present, never null, both answers constant - or a Nullable<T>, where both
            // answers are just HasValue.
            //
            // Both are named *statically*, which is what keeps them alive under AOT. This used to go
            // through MakeGenericType, which ILC cannot see: StructValueChecker<TStruct> was never
            // generated, and the first serialize of an affected member threw "missing native code".
            ?? (CanBeNull ? NullableValueChecker<T>.Instance : NonNullValueChecker<T>.Instance);

        public static readonly bool CanBePacked = !IsReferenceType && TypeHelper.CanBePacked(typeof(T));

        public static readonly T? Default = typeof(T) == typeof(string) ? (T)(object)"" : default;

        // NonTrivialDefault and Factory moved to TypeHelperConstruct<T> - see the note there.

        // make sure we don't cast null value-types to NREs
        [MethodImpl(ProtoReader.HotPath)]
        public static T? FromObject(object? value) => value is null ? default : (T)value;


    }

    internal interface IValueChecker<in T>
    {
        bool HasNonTrivialValue(T value);
        bool IsNull(T? value);
    }
    internal sealed class ReferenceValueChecker : IValueChecker<object>
    {
        private ReferenceValueChecker() { }
        public static readonly ReferenceValueChecker Instance = new ReferenceValueChecker();

        /// <summary>
        /// Indicates whether a value is non-null and needs serialization (non-zero, not an empty string, etc)
        /// </summary>
        bool IValueChecker<object>.HasNonTrivialValue(object value) => value is not null;
        /// <summary>
        /// Indicates whether a value is null
        /// </summary>
        bool IValueChecker<object>.IsNull(object? value) => value is null;
    }
    /// <summary>
    /// The checker for a non-nullable value type, where both answers are constants.
    /// </summary>
    /// <remarks>
    /// Deliberately unconstrained, so <see cref="TypeHelper{T}"/> can name it without knowing that
    /// T is a struct — which is what makes it statically reachable, and so AOT-safe.
    /// </remarks>
    internal sealed class NonNullValueChecker<T> : IValueChecker<T>
    {
        private NonNullValueChecker() { }
        public static readonly NonNullValueChecker<T> Instance = new NonNullValueChecker<T>();
        bool IValueChecker<T>.HasNonTrivialValue(T value) => true;
        bool IValueChecker<T>.IsNull(T? value) => false;
    }

    /// <summary>
    /// The checker for a <see cref="Nullable{T}"/>, where both answers are just <c>HasValue</c>.
    /// </summary>
    /// <remarks>
    /// Unconstrained for the same reason <see cref="NonNullValueChecker{T}"/> is: so that
    /// <see cref="TypeHelper{T}"/> can name it without knowing the underlying type, which is what
    /// makes it statically reachable and so AOT-safe. The <c>is null</c> test looks like it would
    /// box, but a box of a nullable followed by a null comparison is a JIT peephole that reads
    /// <c>HasValue</c> directly — and this generic is specialised per value type, so it is seen.
    /// </remarks>
    internal sealed class NullableValueChecker<T> : IValueChecker<T>
    {
        private NullableValueChecker() { }
        public static readonly NullableValueChecker<T> Instance = new NullableValueChecker<T>();
        bool IValueChecker<T>.HasNonTrivialValue(T value) => value is not null;
        bool IValueChecker<T>.IsNull(T? value) => value is null;
    }
}
