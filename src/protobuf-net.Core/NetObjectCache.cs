using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProtoBuf
{
    internal sealed class NetObjectCache
    {
        // Writers are pooled, and so is their cache: keeping its capacity saves growing it again for every
        // serialization. An unusually large object graph must not pin its memory in the pool, though.
        // The cap applies per pooled writer, and writers are pooled per thread plus a small shared pool
        // (see Pool<T>), for each kind of writer. Each of them keeps at most the dictionary size reached
        // for this many entries, roughly 1.3k slots.
        internal const int MaxRetainedKnownLengths = 1024;

        private
#if NET
            readonly
#endif
            Dictionary<ObjectKey, long> _knownLengths = new();

        [StructLayout(LayoutKind.Auto)]
        private readonly struct ObjectKey : IEquatable<ObjectKey>
        {
            private readonly object _obj;
            private readonly Type _subTypeLevel; // null means "root type" (from the perspective of the serializer)
            [MethodImpl(ProtoReader.HotPath)]
            public ObjectKey(object obj, Type subTypeLevel)
            {
                _obj = obj;
                _subTypeLevel = subTypeLevel;
            }
            public override string ToString() => $"{_subTypeLevel}/{_obj}";

            [MethodImpl(ProtoReader.HotPath)]
            public override int GetHashCode() => RuntimeHelpers.GetHashCode(_obj) ^ (_subTypeLevel?.GetHashCode() ?? 0);
            [MethodImpl(ProtoReader.HotPath)]
            public override bool Equals(object obj) => obj is ObjectKey key && Equals(key);
            [MethodImpl(ProtoReader.HotPath)]
            public bool Equals(ObjectKey other) => this._obj == other._obj & this._subTypeLevel == other._subTypeLevel;
        }

        int _hit, _miss;

        [MethodImpl(ProtoReader.HotPath)]
        public bool TryGetKnownLength(object obj, Type subTypeLevel, out long length)
        {
            if (_knownLengths.TryGetValue(new ObjectKey(obj, subTypeLevel), out length))
            {
                _hit++;
                return true;
            }
            else
            {
                _miss++;
                length = default;
                return false;
            }
        }

        public void SetKnownLength(object obj, Type subTypeLevel, long length)
        {
            var key = new ObjectKey(obj, subTypeLevel);
            _knownLengths[key] = length;
        }

#if FEAT_DYNAMIC_REF

        private List<object> underlyingList;

        private List<object> List => underlyingList ?? (underlyingList = new List<object>());

        internal const int Root = 0;
        internal object GetKeyedObject(int key)
        {
            if (key-- == Root)
            {
                if (rootObject is null) ThrowHelper.ThrowProtoException("No root object assigned");
                return rootObject;
            }
            var list = List;

            if (key < 0 || key >= list.Count)
            {
                Debug.WriteLine("Missing key: " + key);
                ThrowHelper.ThrowProtoException("Internal error; a missing key occurred");
            }

            object tmp = list[key];
            if (tmp is null)
            {
                ThrowHelper.ThrowProtoException("A deferred key does not have a value yet");
            }
            return tmp;
        }

        internal void SetKeyedObject(int key, object value)
        {
            if (key-- == Root)
            {
                if (value is null) ThrowHelper.ThrowArgumentNullException(nameof(value));
                if (rootObject is object && ((object)rootObject != (object)value)) ThrowHelper.ThrowProtoException("The root object cannot be reassigned");
                rootObject = value;
            }
            else
            {
                var list = List;
                if (key == list.Count)
                {
                    list.Add(value);
                }
                else if (key < list.Count)
                {
                    object oldVal = list[key];
                    if (oldVal is null)
                    {
                        list[key] = value;
                    }
                    else if (!ReferenceEquals(oldVal, value))
                    {
                        ThrowHelper.ThrowProtoException("Reference-tracked objects cannot change reference");
                    } // otherwise was the same; nothing to do
                }
                else
                {
                    ThrowHelper.ThrowProtoException("Internal error; a key mismatch occurred");
                }
            }
        }

        private object rootObject;
        internal int AddObjectKey(object value, out bool existing)
        {
            if (value is null) ThrowHelper.ThrowArgumentNullException(nameof(value));

            if ((object)value == (object)rootObject) // (object) here is no-op, but should be
            {                                        // preserved even if this was typed - needs ref-check
                existing = true;
                return Root;
            }

            string s = value as string;
            var list = List;
            int index;

            if (s is null)
            {
                if (objectKeys is null)
                {
                    objectKeys = new Dictionary<object, int>(ReferenceComparer.Default);
                    index = -1;
                }
                else
                {
                    if (!objectKeys.TryGetValue(value, out index)) index = -1;
                }
            }
            else
            {
                if (stringKeys is null)
                {
                    stringKeys = new Dictionary<string, int>();
                    index = -1;
                }
                else
                {
                    if (!stringKeys.TryGetValue(s, out index)) index = -1;
                }
            }

            if (!(existing = index >= 0))
            {
                index = list.Count;
                list.Add(value);
                if (s is null)
                {
                    objectKeys.Add(value, index);
                }
                else
                {
                    stringKeys.Add(s, index);
                }
            }
            return index + 1;
        }

        private int trapStartIndex; // defaults to 0 - optimization for RegisterTrappedObject
                                    // to make it faster at seeking to find deferred-objects

        internal void RegisterTrappedObject(object value)
        {
            if (rootObject is null)
            {
                rootObject = value;
            }
            else
            {
                if (underlyingList is object)
                {
                    for (int i = trapStartIndex; i < underlyingList.Count; i++)
                    {
                        trapStartIndex = i + 1; // things never *become* null; whether or
                                                // not the next item is null, it will never
                                                // need to be checked again

                        if (underlyingList[i] is null)
                        {
                            underlyingList[i] = value;
                            break;
                        }
                    }
                }
            }
        }

        private Dictionary<string, int> stringKeys;

        private System.Collections.Generic.Dictionary<object, int> objectKeys;
        internal sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public readonly static ReferenceComparer Default = new ReferenceComparer();
            private ReferenceComparer() { }

            bool IEqualityComparer<object>.Equals(object x, object y)
            {
                return x == y; // ref equality
            }

            int IEqualityComparer<object>.GetHashCode(object obj)
            {
                return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
            }
        }
#endif

        internal void Clear()
        {
#if FEAT_DYNAMIC_REF
            trapStartIndex = 0;
            rootObject = null;
            if (underlyingList is object) underlyingList.Clear();
            if (stringKeys is object) stringKeys.Clear();
            if (objectKeys is object) objectKeys.Clear();
#endif
            // The capacity only grows while the cache is in use, so the number of entries tells whether
            // it grew beyond what is retained. Shrinking it to the retained size instead would allocate
            // that anew, and the next large graph would outgrow it anyway.
            if (_knownLengths.Count > MaxRetainedKnownLengths)
            {
#if NET
                _knownLengths.Clear();
                _knownLengths.TrimExcess();
#else
                _knownLengths = new(); // reinitialize the Dictionary<> to free up all allocated memory
#endif
            }
            else
            {
                _knownLengths.Clear();
            }
            _hit = _miss = 0;
        }

        internal int LengthHits => _hit;
        internal int LengthMisses => _miss;

        internal void InitializeFrom(NetObjectCache obj)
        {
            if (obj is not null)
            {
                _knownLengths.Clear();
#if NET
                _knownLengths.EnsureCapacity(obj._knownLengths.Count);
#endif
                foreach (var pair in obj._knownLengths)
                    _knownLengths.Add(pair.Key, pair.Value);
            }
        }

        internal void CopyBack(NetObjectCache obj)
        {
            if (obj is not null)
            {
                obj._hit += _hit;
                obj._miss += _miss;
            }
        }
    }
}
