using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Editor.Core.Sync;
using Ghost.Graphics.Core;
using Ghost.Studio.Controls;
using Misaki.HighPerformance.Mathematics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;
using ArcColorPicker = TKCode.Arc.ColorPicker;
using ArcInput = TKCode.Arc.Input;

namespace Ghost.Studio.Panels;

public sealed partial class InspectorPanelControl
{
    private const int MAX_RECURSIVE_DEPTH = 4;

    private delegate Control CustomPropertyDrawerDelegate(Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange);

    private readonly Dictionary<Type, CustomPropertyDrawerDelegate> _customDrawers = new Dictionary<Type, CustomPropertyDrawerDelegate>();

    private void InitializeCustomDrawers()
    {
        // TODO: Use reflection/source generation based on [CustomPropertyDrawer(typeof(...))] attributes on static methods to register drawers automatically.
        _customDrawers[typeof(RenderingLayerMask)] = DrawRenderingLayerMask;
    }

    internal Control BuildTypedValueEditor(Type valueType, string fieldName, Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, PropertyNode? cacheKey = null, int depth = 0, HashSet<Type>? visitedTypes = null, InspectorPropertyMetadata? metadata = null)
    {
        var meta = metadata ?? InspectorPropertyMetadata.Empty;
        if (_customDrawers.TryGetValue(valueType, out var customDrawer))
        {
            return customDrawer(getter, applyLive, commitChange);
        }

        if (valueType == typeof(Color32))
        {
            float GetComp(int idx)
            {
                var c = getter() is Color32 c32 ? c32 : default;
                return idx == 0 ? c.r : (idx == 1 ? c.g : (idx == 2 ? c.b : c.a));
            }

            static byte ClampByte(float v) => (byte)Math.Clamp(MathF.Round(v), 0.0f, 255.0f);
            static Color32 MakeC32(float r, float g, float b, float a) => new Color32(ClampByte(r), ClampByte(g), ClampByte(b), ClampByte(a));

            return CreateMultiFloatEditor(new[] { "R", "G", "B", "A" }, new[] { StudioInspectorWidgets.AxisXColor, StudioInspectorWidgets.AxisYColor, StudioInspectorWidgets.AxisZColor, StudioInspectorWidgets.AxisWColor }, 1.0f, null, GetComp,
                (idx, val) => applyLive(MakeC32(idx == 0 ? val : GetComp(0), idx == 1 ? val : GetComp(1), idx == 2 ? val : GetComp(2), idx == 3 ? val : GetComp(3))),
                (idx, startComp, endComp) => commitChange(
                    MakeC32(idx == 0 ? startComp : GetComp(0), idx == 1 ? startComp : GetComp(1), idx == 2 ? startComp : GetComp(2), idx == 3 ? startComp : GetComp(3)),
                    MakeC32(idx == 0 ? endComp : GetComp(0), idx == 1 ? endComp : GetComp(1), idx == 2 ? endComp : GetComp(2), idx == 3 ? endComp : GetComp(3))),
                isColor: true, hasAlpha: true, getter, applyLive, commitChange, isHdr: false, showAlphaChannel: meta.ShowAlpha, isByteColor: true, isDelayed: meta.IsDelayed);
        }

        if (valueType == typeof(Color128))
        {
            float GetComp(int idx)
            {
                var c = getter() is Color128 c128 ? c128 : new Color128(1.0f, 1.0f, 1.0f, 1.0f);
                return idx == 0 ? c.r : (idx == 1 ? c.g : (idx == 2 ? c.b : c.a));
            }

            static Color128 MakeC128(float r, float g, float b, float a) => new Color128(r, g, b, a);

            return CreateMultiFloatEditor(new[] { "R", "G", "B", "A" }, new[] { StudioInspectorWidgets.AxisXColor, StudioInspectorWidgets.AxisYColor, StudioInspectorWidgets.AxisZColor, StudioInspectorWidgets.AxisWColor }, 0.05f, null, GetComp,
                (idx, val) => applyLive(MakeC128(idx == 0 ? val : GetComp(0), idx == 1 ? val : GetComp(1), idx == 2 ? val : GetComp(2), idx == 3 ? val : GetComp(3))),
                (idx, startComp, endComp) => commitChange(
                    MakeC128(idx == 0 ? startComp : GetComp(0), idx == 1 ? startComp : GetComp(1), idx == 2 ? startComp : GetComp(2), idx == 3 ? startComp : GetComp(3)),
                    MakeC128(idx == 0 ? endComp : GetComp(0), idx == 1 ? endComp : GetComp(1), idx == 2 ? endComp : GetComp(2), idx == 3 ? endComp : GetComp(3))),
                isColor: true, hasAlpha: true, getter, applyLive, commitChange, isHdr: meta.IsHdr, showAlphaChannel: meta.ShowAlpha, isByteColor: false, isDelayed: meta.IsDelayed);
        }

        if (valueType == typeof(bool))
        {
            var cb = new Checkbox
            {
                IsChecked = getter() is bool b && b,
                MinHeight = 24,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var suppress = false;
            cb.IsCheckedChanged += (_, _) =>
            {
                if (suppress)
                {
                    return;
                }

                var oldVal = getter() is bool prev && prev;
                var newVal = cb.IsChecked == true;
                if (oldVal != newVal)
                {
                    commitChange(oldVal, newVal);
                }
            };
            _liveRefreshers.Add(() =>
            {
                var cur = getter() is bool bVal && bVal;
                if (cb.IsChecked != cur)
                {
                    suppress = true;
                    cb.IsChecked = cur;
                    suppress = false;
                }
            });
            return cb;
        }

        if ((valueType == typeof(uint) || valueType == typeof(int)) && meta.IsToggle)
        {
            var isUnsigned = valueType == typeof(uint);
            bool ReadToggle() => isUnsigned ? (getter() is uint u && u != 0) : (getter() is int iv && iv != 0);
            object BoxToggle(bool b) => isUnsigned ? (b ? 1u : 0u) : (b ? 1 : 0);

            var cb = new Checkbox
            {
                IsChecked = ReadToggle(),
                MinHeight = 24,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var suppress = false;
            cb.IsCheckedChanged += (_, _) =>
            {
                if (suppress)
                {
                    return;
                }

                var oldB = ReadToggle();
                var newB = cb.IsChecked == true;
                if (oldB != newB)
                {
                    commitChange(BoxToggle(oldB), BoxToggle(newB));
                }
            };
            _liveRefreshers.Add(() =>
            {
                var cur = ReadToggle();
                if (cb.IsChecked != cur)
                {
                    suppress = true;
                    cb.IsChecked = cur;
                    suppress = false;
                }
            });
            return cb;
        }

        if ((valueType == typeof(uint) || valueType == typeof(int)) && meta.EnumOptions is { Length: > 0 } enumOpts)
        {
            var isUnsigned = valueType == typeof(uint);
            var indices = new List<int>(enumOpts.Length);
            for (var i = 0; i < enumOpts.Length; i++)
            {
                indices.Add(i);
            }

            int ReadIdx()
            {
                var raw = isUnsigned ? (getter() is uint uv ? (int)Math.Min(uv, int.MaxValue) : 0) : (getter() is int iv ? iv : 0);
                return Math.Clamp(raw, 0, enumOpts.Length - 1);
            }

            object BoxIdx(int idx) => isUnsigned ? (uint)Math.Max(0, idx) : idx;

            var select = new Select
            {
                ItemsSource = indices,
                SelectedItem = ReadIdx(),
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextSelector = v => v is int idx && idx >= 0 && idx < enumOpts.Length ? enumOpts[idx] : string.Empty,
            };
            var suppress = false;
            select.SelectionChanged += (_, _) =>
            {
                if (suppress || select.SelectedItem is not int nextIdx)
                {
                    return;
                }

                var oldIdx = ReadIdx();
                if (oldIdx != nextIdx)
                {
                    commitChange(BoxIdx(oldIdx), BoxIdx(nextIdx));
                }
            };
            _liveRefreshers.Add(() =>
            {
                var cur = ReadIdx();
                if (select.SelectedItem is not int sel || sel != cur)
                {
                    suppress = true;
                    select.SelectedItem = cur;
                    suppress = false;
                }
            });
            return select;
        }

        if (valueType.IsEnum)
        {
            var enumValues = Enum.GetValues(valueType);
            var list = new List<object>(enumValues.Length);
            foreach (var v in enumValues)
            {
                if (v != null)
                {
                    list.Add(v);
                }
            }

            var select = new Select
            {
                ItemsSource = list,
                SelectedItem = getter(),
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextSelector = v => v == null ? string.Empty : HumanizeIdentifier(v.ToString() ?? string.Empty),
            };
            var suppress = false;
            select.SelectionChanged += (_, _) =>
            {
                if (suppress || select.SelectedItem == null)
                {
                    return;
                }

                var oldVal = getter();
                var newVal = select.SelectedItem;
                if (!Equals(oldVal, newVal))
                {
                    commitChange(oldVal, newVal);
                }
            };
            _liveRefreshers.Add(() =>
            {
                var cur = getter();
                if (!Equals(select.SelectedItem, cur))
                {
                    suppress = true;
                    select.SelectedItem = cur;
                    suppress = false;
                }
            });
            return select;
        }

        if (valueType == typeof(string))
        {
            if (meta.MultilineLines > 0)
            {
                var textarea = new Textarea
                {
                    IsLabelVisible = false,
                    Size = ControlSize.Small,
                    FrameMinHeight = meta.MultilineLines * 20 + 16,
                    Text = getter() as string ?? string.Empty,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                void CommitMultiline()
                {
                    var oldVal = getter() as string ?? string.Empty;
                    var nextVal = textarea.Text ?? string.Empty;
                    if (!string.Equals(oldVal, nextVal, StringComparison.Ordinal))
                    {
                        commitChange(oldVal, nextVal);
                    }
                }

                textarea.LostFocus += (_, _) => CommitMultiline();
                _liveRefreshers.Add(() =>
                {
                    if (!textarea.IsKeyboardFocusWithin)
                    {
                        var cur = getter() as string ?? string.Empty;
                        if (!string.Equals(textarea.Text, cur, StringComparison.Ordinal))
                        {
                            textarea.Text = cur;
                        }
                    }
                });
                return textarea;
            }

            var box = new ArcInput
            {
                IsLabelVisible = false,
                Size = ControlSize.Small,
                Text = getter() as string ?? string.Empty,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            void Commit()
            {
                var oldVal = getter() as string ?? string.Empty;
                var nextVal = box.Text ?? string.Empty;
                if (!string.Equals(oldVal, nextVal, StringComparison.Ordinal))
                {
                    commitChange(oldVal, nextVal);
                }
            }

            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Commit();
                    e.Handled = true;
                }
            };
            box.LostFocus += (_, _) => Commit();
            _liveRefreshers.Add(() =>
            {
                if (!box.IsKeyboardFocusWithin)
                {
                    var cur = getter() as string ?? string.Empty;
                    if (!string.Equals(box.Text, cur, StringComparison.Ordinal))
                    {
                        box.Text = cur;
                    }
                }
            });
            return box;
        }

        if (valueType == typeof(float))
        {
            var resetVal = GetDefaultScalarResetValue(fieldName);
            if (meta.HasSlider && meta.Min.HasValue && meta.Max.HasValue)
            {
                return StudioInspectorWidgets.CreateBoundedSliderControl(
                    getter() is float fInit ? fInit : 0.0f, meta.Min.Value, meta.Max.Value, isInteger: false, meta.IsDelayed, resetVal,
                    v => applyLive((float)v),
                    (s, e) => commitChange((float)s, (float)e),
                    fn => _liveRefreshers.Add(fn),
                    () => getter() is float fCur ? fCur : 0.0f);
            }

            return CreateScrubFloatControl(null, null, 0.05f, resetVal, () => getter() is float f ? f : 0.0f,
                v => applyLive(v),
                (start, end) => commitChange(start, end),
                meta.Min, meta.Max, meta.IsDelayed);
        }

        if (valueType == typeof(double))
        {
            var resetVal = GetDefaultScalarResetValue(fieldName);
            if (meta.HasSlider && meta.Min.HasValue && meta.Max.HasValue)
            {
                return StudioInspectorWidgets.CreateBoundedSliderControl(
                    getter() is double dInit ? dInit : 0.0, meta.Min.Value, meta.Max.Value, isInteger: false, meta.IsDelayed, resetVal,
                    v => applyLive(v),
                    (s, e) => commitChange(s, e),
                    fn => _liveRefreshers.Add(fn),
                    () => getter() is double dCur ? dCur : 0.0);
            }

            return CreateScrubFloatControl(null, null, 0.05f, resetVal, () => getter() is double d ? (float)d : 0.0f,
                v => applyLive((double)v),
                (start, end) => commitChange((double)start, (double)end),
                meta.Min, meta.Max, meta.IsDelayed);
        }

        if (valueType == typeof(int))
        {
            if (meta.HasSlider && meta.Min.HasValue && meta.Max.HasValue)
            {
                return StudioInspectorWidgets.CreateBoundedSliderControl(
                    getter() is int iInit ? iInit : 0, meta.Min.Value, meta.Max.Value, isInteger: true, meta.IsDelayed, null,
                    v => applyLive((int)Math.Round(v)),
                    (s, e) => commitChange((int)Math.Round(s), (int)Math.Round(e)),
                    fn => _liveRefreshers.Add(fn),
                    () => getter() is int iCur ? iCur : 0);
            }

            return CreateScrubIntControl(meta.Min ?? double.NegativeInfinity, meta.Max ?? double.PositiveInfinity, () => getter() is int iv ? iv : 0,
                v => applyLive(v),
                (start, end) => commitChange(start, end),
                meta.IsDelayed);
        }

        if (valueType == typeof(uint))
        {
            var effMin = Math.Max(0.0, meta.Min ?? 0.0);
            if (meta.HasSlider && meta.Max.HasValue && meta.Max.Value > effMin)
            {
                return StudioInspectorWidgets.CreateBoundedSliderControl(
                    getter() is uint uInit ? Math.Min(uInit, int.MaxValue) : 0, effMin, meta.Max.Value, isInteger: true, meta.IsDelayed, null,
                    v => applyLive((uint)Math.Max(0, Math.Round(v))),
                    (s, e) => commitChange((uint)Math.Max(0, Math.Round(s)), (uint)Math.Max(0, Math.Round(e))),
                    fn => _liveRefreshers.Add(fn),
                    () => getter() is uint uCur ? Math.Min(uCur, int.MaxValue) : 0);
            }

            return CreateScrubIntControl(effMin, meta.Max ?? double.PositiveInfinity, () => getter() is uint uv ? (int)Math.Min(uv, int.MaxValue) : 0,
                v => applyLive((uint)Math.Max(0, v)),
                (start, end) => commitChange((uint)Math.Max(0, start), (uint)Math.Max(0, end)),
                meta.IsDelayed);
        }

        if (valueType == typeof(float2) || valueType == typeof(Vector2))
        {
            var isMath = valueType == typeof(float2);
            var resetPerAxis = GetDefaultVectorResetValue(fieldName);
            float GetComp(int idx)
            {
                var raw = getter();
                if (raw is float2 f2) { return idx == 0 ? f2.x : f2.y; }
                if (raw is Vector2 v2) { return idx == 0 ? v2.X : v2.Y; }
                return 0.0f;
            }

            object MakeVec(float x, float y) => isMath ? new float2(x, y) : new Vector2(x, y);
            return CreateMultiFloatEditor(new[] { "X", "Y" }, new[] { StudioInspectorWidgets.AxisXColor, StudioInspectorWidgets.AxisYColor }, 0.05f, resetPerAxis, GetComp,
                (idx, val) => applyLive(MakeVec(idx == 0 ? val : GetComp(0), idx == 1 ? val : GetComp(1))),
                (idx, startComp, endComp) =>
                {
                    var x0 = idx == 0 ? startComp : GetComp(0);
                    var y0 = idx == 1 ? startComp : GetComp(1);
                    var x1 = idx == 0 ? endComp : GetComp(0);
                    var y1 = idx == 1 ? endComp : GetComp(1);
                    commitChange(MakeVec(x0, y0), MakeVec(x1, y1));
                },
                isColor: false, hasAlpha: false, getter, applyLive, commitChange);
        }

        if (valueType == typeof(float3) || valueType == typeof(Vector3))
        {
            var isMath = valueType == typeof(float3);
            var isColor = meta.IsColor;
            var resetPerAxis = GetDefaultVectorResetValue(fieldName);
            float GetComp(int idx)
            {
                var raw = getter();
                if (raw is float3 f3) { return idx == 0 ? f3.x : (idx == 1 ? f3.y : f3.z); }
                if (raw is Vector3 v3) { return idx == 0 ? v3.X : (idx == 1 ? v3.Y : v3.Z); }
                return 0.0f;
            }

            object MakeVec(float x, float y, float z) => isMath ? new float3(x, y, z) : new Vector3(x, y, z);
            var labels = isColor ? new[] { "R", "G", "B" } : new[] { "X", "Y", "Z" };
            return CreateMultiFloatEditor(labels, new[] { StudioInspectorWidgets.AxisXColor, StudioInspectorWidgets.AxisYColor, StudioInspectorWidgets.AxisZColor }, 0.05f, resetPerAxis, GetComp,
                (idx, val) => applyLive(MakeVec(idx == 0 ? val : GetComp(0), idx == 1 ? val : GetComp(1), idx == 2 ? val : GetComp(2))),
                (idx, startComp, endComp) =>
                {
                    var x0 = idx == 0 ? startComp : GetComp(0);
                    var y0 = idx == 1 ? startComp : GetComp(1);
                    var z0 = idx == 2 ? startComp : GetComp(2);
                    var x1 = idx == 0 ? endComp : GetComp(0);
                    var y1 = idx == 1 ? endComp : GetComp(1);
                    var z1 = idx == 2 ? endComp : GetComp(2);
                    commitChange(MakeVec(x0, y0, z0), MakeVec(x1, y1, z1));
                },
                isColor, hasAlpha: false, getter, applyLive, commitChange, isHdr: meta.IsHdr, showAlphaChannel: meta.ShowAlpha, isByteColor: false, isDelayed: meta.IsDelayed);
        }

        if (valueType == typeof(float4) || valueType == typeof(Vector4))
        {
            var isMath = valueType == typeof(float4);
            var isColor = meta.IsColor;
            var resetPerAxis = GetDefaultVectorResetValue(fieldName);
            float GetComp(int idx)
            {
                var raw = getter();
                if (raw is float4 f4) { return idx == 0 ? f4.x : (idx == 1 ? f4.y : (idx == 2 ? f4.z : f4.w)); }
                if (raw is Vector4 v4) { return idx == 0 ? v4.X : (idx == 1 ? v4.Y : (idx == 2 ? v4.Z : v4.W)); }
                return 0.0f;
            }

            object MakeVec(float x, float y, float z, float w) => isMath ? new float4(x, y, z, w) : new Vector4(x, y, z, w);
            var labels = isColor ? new[] { "R", "G", "B", "A" } : new[] { "X", "Y", "Z", "W" };
            return CreateMultiFloatEditor(labels, new[] { StudioInspectorWidgets.AxisXColor, StudioInspectorWidgets.AxisYColor, StudioInspectorWidgets.AxisZColor, StudioInspectorWidgets.AxisWColor }, 0.05f, resetPerAxis, GetComp,
                (idx, val) => applyLive(MakeVec(idx == 0 ? val : GetComp(0), idx == 1 ? val : GetComp(1), idx == 2 ? val : GetComp(2), idx == 3 ? val : GetComp(3))),
                (idx, startComp, endComp) =>
                {
                    var x0 = idx == 0 ? startComp : GetComp(0);
                    var y0 = idx == 1 ? startComp : GetComp(1);
                    var z0 = idx == 2 ? startComp : GetComp(2);
                    var w0 = idx == 3 ? startComp : GetComp(3);
                    var x1 = idx == 0 ? endComp : GetComp(0);
                    var y1 = idx == 1 ? endComp : GetComp(1);
                    var z1 = idx == 2 ? endComp : GetComp(2);
                    var w1 = idx == 3 ? endComp : GetComp(3);
                    commitChange(MakeVec(x0, y0, z0, w0), MakeVec(x1, y1, z1, w1));
                },
                isColor, hasAlpha: true, getter, applyLive, commitChange, isHdr: meta.IsHdr, showAlphaChannel: meta.ShowAlpha, isByteColor: false, isDelayed: meta.IsDelayed);
        }

        if (valueType == typeof(quaternion))
        {
            Vector3 GetEulerDegrees()
            {
                var q = getter() is quaternion qVal ? qVal : quaternion.identity;
                if (cacheKey != null && _eulerCache.TryGetValue(cacheKey, out var cached))
                {
                    var fromCached = quaternion.EulerXYZ(math.radians(cached.X), math.radians(cached.Y), math.radians(cached.Z));
                    if (MathF.Abs(math.dot(q.value, fromCached.value)) > 0.9998f)
                    {
                        return cached;
                    }
                }

                var deg = QuaternionToEulerDegrees(q);
                if (cacheKey != null)
                {
                    _eulerCache[cacheKey] = deg;
                }

                return deg;
            }

            float GetAxis(int idx)
            {
                var e = GetEulerDegrees();
                return idx == 0 ? e.X : (idx == 1 ? e.Y : e.Z);
            }

            quaternion FromDeg(Vector3 deg) => quaternion.EulerXYZ(math.radians(deg.X), math.radians(deg.Y), math.radians(deg.Z));

            return CreateMultiFloatEditor(new[] { "X", "Y", "Z" }, new[] { StudioInspectorWidgets.AxisXColor, StudioInspectorWidgets.AxisYColor, StudioInspectorWidgets.AxisZColor }, 0.35f, 0.0f, GetAxis,
                (idx, val) =>
                {
                    var deg = GetEulerDegrees();
                    var next = new Vector3(idx == 0 ? val : deg.X, idx == 1 ? val : deg.Y, idx == 2 ? val : deg.Z);
                    if (cacheKey != null)
                    {
                        _eulerCache[cacheKey] = next;
                    }

                    applyLive(FromDeg(next));
                },
                (idx, startDeg, endDeg) =>
                {
                    var cur = GetEulerDegrees();
                    var oldVec = new Vector3(idx == 0 ? startDeg : cur.X, idx == 1 ? startDeg : cur.Y, idx == 2 ? startDeg : cur.Z);
                    var newVec = new Vector3(idx == 0 ? endDeg : cur.X, idx == 1 ? endDeg : cur.Y, idx == 2 ? endDeg : cur.Z);
                    if (cacheKey != null)
                    {
                        _eulerCache[cacheKey] = newVec;
                    }

                    commitChange(FromDeg(oldVec), FromDeg(newVec));
                },
                isColor: false, hasAlpha: false, getter, applyLive, commitChange);
        }

        if (valueType == typeof(float4x4))
        {
            return BuildReadOnlyValueControl(getter);
        }

        if (depth < MAX_RECURSIVE_DEPTH && valueType.IsValueType && !valueType.IsPrimitive && !valueType.IsEnum)
        {
            var nextVisited = visitedTypes != null ? new HashSet<Type>(visitedTypes) : new HashSet<Type>();
            if (nextVisited.Add(valueType))
            {
                var nested = TryBuildRecursiveStructEditor(valueType, getter, applyLive, commitChange, depth + 1, nextVisited);
                if (nested != null)
                {
                    return nested;
                }
            }
        }

        return BuildReadOnlyValueControl(getter);
    }

    private Control? TryBuildRecursiveStructEditor(Type structType, Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, int depth, HashSet<Type> visitedTypes)
    {
        var fields = structType.GetFields(BindingFlags.Public | BindingFlags.Instance);
        var inspectable = new List<FieldInfo>(fields.Length);
        for (var i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            if (f.GetCustomAttribute<HideInInspectorAttribute>() != null || HasHideEditorAttribute(f))
            {
                continue;
            }

            inspectable.Add(f);
        }

        if (inspectable.Count == 0)
        {
            return null;
        }

        var stack = new StackPanel { Spacing = 4 };
        for (var i = 0; i < inspectable.Count; i++)
        {
            var subField = inspectable[i];
            var subMeta = InspectorPropertyMetadata.FromMember(subField, subField.FieldType);
            var isReadOnly = subMeta.IsReadOnly;
            var labelText = string.IsNullOrEmpty(subMeta.DisplayName) ? HumanizeIdentifier(subField.Name) : subMeta.DisplayName;

            if (subMeta.SpaceHeight > 0.0)
            {
                stack.Children.Add(new Border { Height = subMeta.SpaceHeight });
            }

            object? SubGetter()
            {
                var parent = getter();
                return parent != null ? subField.GetValue(parent) : null;
            }

            object? BuildUpdatedParent(object? parentVal, object? subVal)
            {
                var boxed = parentVal ?? Activator.CreateInstance(structType);
                if (boxed == null)
                {
                    return null;
                }

                subField.SetValue(boxed, subVal);
                return boxed;
            }

            var subEditor = isReadOnly
                ? BuildReadOnlyValueControl(SubGetter)
                : BuildTypedValueEditor(
                    subField.FieldType,
                    subField.Name,
                    SubGetter,
                    liveSub =>
                    {
                        var nextParent = BuildUpdatedParent(getter(), liveSub);
                        if (nextParent != null)
                        {
                            applyLive(nextParent);
                        }
                    },
                    (oldSub, newSub) =>
                    {
                        var curParent = getter();
                        var oldParent = BuildUpdatedParent(curParent, oldSub);
                        var newParent = BuildUpdatedParent(curParent, newSub);
                        if (oldParent != null && newParent != null && !Equals(oldParent, newParent))
                        {
                            commitChange(oldParent, newParent);
                        }
                    },
                    cacheKey: null,
                    depth: depth,
                    visitedTypes: visitedTypes,
                    metadata: subMeta);

            var subRow = new Grid { ColumnDefinitions = new ColumnDefinitions("38*,62*"), ColumnSpacing = 6 };
            var subLabel = new TextBlock
            {
                Text = labelText,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(subLabel, TextBlock.ForegroundProperty, isReadOnly ? ArcDesignTokenKind.TextMuted : ArcDesignTokenKind.TextSecondary);
            ToolTip.SetTip(subLabel, string.IsNullOrEmpty(subMeta.Tooltip) ? subField.Name : $"{subMeta.Tooltip}\n[{subField.Name}]");
            Grid.SetColumn(subLabel, 0);
            Grid.SetColumn(subEditor, 1);
            subRow.Children.Add(subLabel);
            subRow.Children.Add(subEditor);
            if (subMeta.ShowWhenConditions is { Count: > 0 })
            {
                bool EvalSubShow() => InspectorPropertyMetadata.EvaluateShowWhen(subMeta.ShowWhenConditions, depName =>
                {
                    var parent = getter();
                    var depF = structType.GetField(depName, BindingFlags.Public | BindingFlags.Instance);
                    return parent != null && depF != null ? depF.GetValue(parent) : null;
                });
                subRow.IsVisible = EvalSubShow();
                _liveRefreshers.Add(() => subRow.IsVisible = EvalSubShow());
            }

            stack.Children.Add(subRow);
        }

        var guideBorder = new Border
        {
            BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(8, 2, 0, 2),
            Child = stack,
        };
        ArcTokens.Bind(guideBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        return guideBorder;
    }

    private Control DrawRenderingLayerMask(Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange)
    {
        var summaryText = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var chevronGlyph = new ArcGlyph
        {
            Data = ArcIcons.ChevronDown,
            Size = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        ArcTokens.Bind(chevronGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var buttonContent = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Grid.SetColumn(summaryText, 0);
        Grid.SetColumn(chevronGlyph, 1);
        buttonContent.Children.Add(summaryText);
        buttonContent.Children.Add(chevronGlyph);

        var triggerBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = buttonContent,
        };

        void UpdateSummary()
        {
            var mask = ReadLayerMask(getter());
            summaryText.Text = FormatLayerMaskSummary(mask);
            ToolTip.SetTip(triggerBtn, $"Bitmask: 0x{(uint)mask:X8}");
        }

        UpdateSummary();

        var layerChecks = new Checkbox[32];
        var suppressChecks = false;
        var hexReadout = new TextBlock
        {
            FontSize = 11,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(hexReadout, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        void SyncPopoverState()
        {
            suppressChecks = true;
            var raw = (uint)ReadLayerMask(getter());
            hexReadout.Text = $"0x{raw:X8}";
            for (var bit = 0; bit < 32; bit++)
            {
                layerChecks[bit].IsChecked = (raw & (1u << bit)) != 0;
            }

            suppressChecks = false;
        }

        var titleText = new TextBlock { Text = "Rendering Layers", FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var allBtn = new ArcButton { Content = "Everything", Variant = ButtonVariant.Ghost, Size = ControlSize.Small };
        var noneBtn = new ArcButton { Content = "Nothing", Variant = ButtonVariant.Ghost, Size = ControlSize.Small };

        allBtn.Click += (_, _) =>
        {
            var oldMask = ReadLayerMask(getter());
            if (oldMask != RenderingLayerMask.All)
            {
                commitChange(oldMask, RenderingLayerMask.All);
                UpdateSummary();
                SyncPopoverState();
            }
        };

        noneBtn.Click += (_, _) =>
        {
            var oldMask = ReadLayerMask(getter());
            if (oldMask != RenderingLayerMask.Empty)
            {
                commitChange(oldMask, RenderingLayerMask.Empty);
                UpdateSummary();
                SyncPopoverState();
            }
        };

        var headerBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 4,
        };
        Grid.SetColumn(titleText, 0);
        Grid.SetColumn(allBtn, 1);
        Grid.SetColumn(noneBtn, 2);
        headerBar.Children.Add(titleText);
        headerBar.Children.Add(allBtn);
        headerBar.Children.Add(noneBtn);

        var layerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
            ColumnSpacing = 6,
            RowSpacing = 2,
        };
        for (var r = 0; r < 8; r++)
        {
            layerGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        for (var bit = 0; bit < 32; bit++)
        {
            var bitIdx = bit;
            var cb = new Checkbox
            {
                Content = bitIdx == 0 ? "0*" : bitIdx.ToString(CultureInfo.InvariantCulture),
                FontSize = 11,
                MinHeight = 22,
            };
            if (bitIdx == 0)
            {
                ToolTip.SetTip(cb, "Layer 0 (Default)");
            }

            cb.IsCheckedChanged += (_, _) =>
            {
                if (suppressChecks)
                {
                    return;
                }

                var oldMask = ReadLayerMask(getter());
                var raw = (uint)oldMask;
                var nextRaw = cb.IsChecked == true ? (raw | (1u << bitIdx)) : (raw & ~(1u << bitIdx));
                var nextMask = new RenderingLayerMask(nextRaw);
                if (oldMask != nextMask)
                {
                    commitChange(oldMask, nextMask);
                    UpdateSummary();
                    hexReadout.Text = $"0x{nextRaw:X8}";
                }
            };

            layerChecks[bitIdx] = cb;
            Grid.SetRow(cb, bitIdx % 8);
            Grid.SetColumn(cb, bitIdx / 8);
            layerGrid.Children.Add(cb);
        }

        var divider = new Border { Height = 1, Margin = new Thickness(0, 2) };
        ArcTokens.Bind(divider, Border.BackgroundProperty, ArcDesignTokenKind.BorderSubtle);

        var footerBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var hintText = new TextBlock { Text = "* Layer 0 = Default", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(hintText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        Grid.SetColumn(hintText, 0);
        Grid.SetColumn(hexReadout, 1);
        footerBar.Children.Add(hintText);
        footerBar.Children.Add(hexReadout);

        var popBody = new StackPanel { Width = 264, Spacing = 6, Margin = new Thickness(4) };
        popBody.Children.Add(headerBar);
        popBody.Children.Add(divider);
        popBody.Children.Add(layerGrid);
        popBody.Children.Add(footerBar);

        var popover = new Popover
        {
            Placement = PopoverPlacement.Bottom,
            Alignment = PopoverAlignment.End,
            TriggerMode = PopoverTriggerMode.Manual,
            Content = popBody,
        };
        Popover.SetAttach(triggerBtn, popover);
        triggerBtn.Click += (_, _) =>
        {
            SyncPopoverState();
            popover.IsOpen = !popover.IsOpen;
        };

        _liveRefreshers.Add(() =>
        {
            UpdateSummary();
            if (popover.IsOpen)
            {
                SyncPopoverState();
            }
        });

        return triggerBtn;
    }

    private Control CreateMultiFloatEditor(string[] labels, Color[] chipColors, float dragSpeed, float? resetPerAxis, Func<int, float> getComp, Action<int, float> applyComp, Action<int, float, float> commitComp, bool isColor, bool hasAlpha, Func<object?> rawGetter, Action<object?> applyRaw, Action<object?, object?> commitRaw, bool isHdr = false, bool showAlphaChannel = true, bool isByteColor = false, bool isDelayed = false)
    {
        var effectiveHasAlpha = hasAlpha && (!isColor || showAlphaChannel);
        var channelCount = isColor ? (effectiveHasAlpha ? Math.Min(4, labels.Length) : Math.Min(3, labels.Length)) : labels.Length;
        double? compMin = isColor ? 0.0 : null;
        double? compMax = isColor && !isHdr ? (isByteColor ? 255.0 : 1.0) : null;

        var vectorGrid = new Grid { ColumnSpacing = 4 };
        for (var i = 0; i < channelCount; i++)
        {
            vectorGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var idx = i;
            var ctrl = CreateScrubFloatControl(labels[idx], chipColors[idx], dragSpeed, resetPerAxis,
                () => getComp(idx),
                v => applyComp(idx, v),
                (s, e) => commitComp(idx, s, e),
                compMin, compMax, isDelayed, isByteColor);
            Grid.SetColumn(ctrl, idx);
            vectorGrid.Children.Add(ctrl);
        }

        if (!isColor)
        {
            return vectorGrid;
        }

        var scaleToByte = isByteColor ? 1.0f : 255.0f;
        var scaleFromByte = isByteColor ? 1.0f : (1.0f / 255.0f);

        Color ReadColor()
        {
            var r = (byte)Math.Clamp(MathF.Round(getComp(0) * scaleToByte), 0.0f, 255.0f);
            var g = (byte)Math.Clamp(MathF.Round(getComp(1) * scaleToByte), 0.0f, 255.0f);
            var b = (byte)Math.Clamp(MathF.Round(getComp(2) * scaleToByte), 0.0f, 255.0f);
            var a = effectiveHasAlpha ? (byte)Math.Clamp(MathF.Round(getComp(3) * scaleToByte), 0.0f, 255.0f) : (byte)255;
            return Color.FromArgb(a, r, g, b);
        }

        object ColorToValue(Color c, object? templateRaw)
        {
            if (templateRaw is Color32) { return new Color32(c.R, c.G, c.B, effectiveHasAlpha ? c.A : (templateRaw is Color32 prev32 ? prev32.a : (byte)255)); }
            var rf = c.R * scaleFromByte;
            var gf = c.G * scaleFromByte;
            var bf = c.B * scaleFromByte;
            var af = effectiveHasAlpha ? c.A * scaleFromByte : getComp(3);
            if (templateRaw is Color128) { return new Color128(rf, gf, bf, af); }
            if (templateRaw is float3) { return new float3(rf, gf, bf); }
            if (templateRaw is Vector3) { return new Vector3(rf, gf, bf); }
            if (templateRaw is float4) { return new float4(rf, gf, bf, af); }
            return new Vector4(rf, gf, bf, af);
        }

        var colorPicker = StudioInspectorWidgets.CreateCompactColorPicker(ReadColor());

        bool IsHdrColor()
        {
            return isHdr && !isByteColor && (getComp(0) > 1.0f || getComp(1) > 1.0f || getComp(2) > 1.0f || (effectiveHasAlpha && getComp(3) > 1.0f));
        }

        void UpdateSwatchTooltip()
        {
            ToolTip.SetTip(colorPicker, IsHdrColor() ? $"{colorPicker.HexValue} (HDR)" : colorPicker.HexValue);
        }

        UpdateSwatchTooltip();

        var suppressColorEvent = false;
        object? dragStartRaw = null;
        var hasDragStart = false;

        colorPicker.PropertyChanged += (_, e) =>
        {
            if (e.Property != ArcColorPicker.IsDropDownOpenProperty)
            {
                return;
            }

            if (colorPicker.IsDropDownOpen)
            {
                dragStartRaw = rawGetter();
                hasDragStart = true;
            }
            else if (hasDragStart)
            {
                hasDragStart = false;
                var finalRaw = ColorToValue(colorPicker.Color, dragStartRaw);
                if (!Equals(dragStartRaw, finalRaw))
                {
                    commitRaw(dragStartRaw, finalRaw);
                }
            }
        };

        colorPicker.ColorChanged += (_, e) =>
        {
            if (suppressColorEvent)
            {
                return;
            }

            var template = dragStartRaw ?? rawGetter();
            var nextVal = ColorToValue(e.NewColor, template);
            if (colorPicker.IsDropDownOpen)
            {
                applyRaw(nextVal);
            }
            else
            {
                var oldVal = rawGetter();
                if (!Equals(oldVal, nextVal))
                {
                    commitRaw(oldVal, nextVal);
                }
            }

            UpdateSwatchTooltip();
        };

        _liveRefreshers.Add(() =>
        {
            if (!colorPicker.IsDropDownOpen)
            {
                var c = ReadColor();
                if (colorPicker.Color != c)
                {
                    suppressColorEvent = true;
                    colorPicker.Color = c;
                    suppressColorEvent = false;
                }
            }

            UpdateSwatchTooltip();
        });

        var colorRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(vectorGrid, 0);
        Grid.SetColumn(colorPicker, 1);
        colorRow.Children.Add(vectorGrid);
        colorRow.Children.Add(colorPicker);
        return colorRow;
    }

    private Control CreateScrubFloatControl(string? axisLabel, Color? axisColor, float dragSpeed, float? resetValue, Func<float> getter, Action<float> applyLive, Action<float, float> commitChange, double? minimum = null, double? maximum = null, bool isDelayed = false, bool isInteger = false)
    {
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Minimum = minimum ?? double.NegativeInfinity,
            Maximum = maximum ?? double.PositiveInfinity,
            Step = isInteger ? 1.0 : dragSpeed,
            FineStep = isInteger ? 1.0 : dragSpeed * 0.1,
            CoarseStep = isInteger ? 10.0 : dragSpeed * 10.0,
            Precision = isInteger ? 0 : 3,
            PixelsPerStep = isInteger ? 4 : 2,
            Value = getter(),
            ResetValue = resetValue,
            Label = StudioInspectorWidgets.CreateAxisHandleContent(axisLabel, axisColor),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var suppress = false;
        if (!isDelayed)
        {
            scrub.ValueChanged += (_, e) =>
            {
                if (suppress || e.ChangeSource == ScrubInputChangeSource.Programmatic)
                {
                    return;
                }

                applyLive((float)e.NewValue);
            };
        }

        scrub.ValueCommitted += (_, e) =>
        {
            if (suppress)
            {
                return;
            }

            var oldF = (float)e.OldValue;
            var newF = (float)e.NewValue;
            if (MathF.Abs(newF - oldF) > 1e-6f || isDelayed)
            {
                commitChange(oldF, newF);
            }
        };

        _liveRefreshers.Add(() =>
        {
            if (scrub.IsScrubbing || scrub.IsKeyboardFocusWithin)
            {
                return;
            }

            var cur = getter();
            if (Math.Abs(scrub.Value - cur) > 1e-5)
            {
                suppress = true;
                scrub.Value = cur;
                suppress = false;
            }
        });

        return scrub;
    }

    private Control CreateScrubIntControl(double minimum, double maximum, Func<int> getter, Action<int> applyLive, Action<int, int> commitChange, bool isDelayed = false)
    {
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Minimum = minimum,
            Maximum = maximum,
            Step = 1,
            FineStep = 1,
            CoarseStep = 10,
            Precision = 0,
            PixelsPerStep = 4,
            Value = getter(),
            Label = StudioInspectorWidgets.CreateAxisHandleContent(null, null),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var suppress = false;
        if (!isDelayed)
        {
            scrub.ValueChanged += (_, e) =>
            {
                if (suppress || e.ChangeSource == ScrubInputChangeSource.Programmatic)
                {
                    return;
                }

                applyLive((int)Math.Round(e.NewValue));
            };
        }

        scrub.ValueCommitted += (_, e) =>
        {
            if (suppress)
            {
                return;
            }

            var oldI = (int)Math.Round(e.OldValue);
            var newI = (int)Math.Round(e.NewValue);
            if (oldI != newI || isDelayed)
            {
                commitChange(oldI, newI);
            }
        };

        _liveRefreshers.Add(() =>
        {
            if (scrub.IsScrubbing || scrub.IsKeyboardFocusWithin)
            {
                return;
            }

            var cur = getter();
            if (Math.Abs(scrub.Value - cur) >= 0.5)
            {
                suppress = true;
                scrub.Value = cur;
                suppress = false;
            }
        });

        return scrub;
    }

    private Control BuildReadOnlyValueControl(Func<object?> getter)
    {
        var text = new TextBlock
        {
            Text = FormatReadOnlyValue(getter()),
            FontSize = 11.5,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(text, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        _liveRefreshers.Add(() =>
        {
            var formatted = FormatReadOnlyValue(getter());
            if (!string.Equals(text.Text, formatted, StringComparison.Ordinal))
            {
                text.Text = formatted;
            }
        });
        return text;
    }

    private static float? GetDefaultScalarResetValue(string fieldName)
    {
        if (fieldName.Contains("weight", StringComparison.OrdinalIgnoreCase)
            || fieldName.Contains("dimmer", StringComparison.OrdinalIgnoreCase)
            || fieldName.Contains("multiplier", StringComparison.OrdinalIgnoreCase))
        {
            return 1.0f;
        }

        return null;
    }

    private static float? GetDefaultVectorResetValue(string fieldName)
    {
        if (fieldName.Contains("scale", StringComparison.OrdinalIgnoreCase))
        {
            return 1.0f;
        }

        if (fieldName.Contains("position", StringComparison.OrdinalIgnoreCase) || fieldName.Contains("rotation", StringComparison.OrdinalIgnoreCase))
        {
            return 0.0f;
        }

        return null;
    }

    private static RenderingLayerMask ReadLayerMask(object? raw)
    {
        return raw is RenderingLayerMask mask ? mask : RenderingLayerMask.All;
    }

    private static string FormatLayerMaskSummary(RenderingLayerMask mask)
    {
        var raw = (uint)mask;
        if (raw == 0)
        {
            return "Nothing";
        }

        if (raw == uint.MaxValue)
        {
            return "Everything";
        }

        var count = BitOperations.PopCount(raw);
        if (count == 1)
        {
            var bit = BitOperations.TrailingZeroCount(raw);
            return bit == 0 ? "Default (0)" : $"Layer {bit}";
        }

        if (count <= 2)
        {
            var parts = new List<string>(2);
            for (var bit = 0; bit < 32; bit++)
            {
                if ((raw & (1u << bit)) != 0)
                {
                    parts.Add(bit == 0 ? "Default" : $"L{bit}");
                }
            }

            return string.Join(", ", parts);
        }

        return $"Mixed ({count} layers)";
    }

    private static bool HasHideEditorAttribute(MemberInfo member)
    {
        var attrs = member.GetCustomAttributes(false);
        for (var i = 0; i < attrs.Length; i++)
        {
            var name = attrs[i].GetType().Name;
            if (string.Equals(name, "HideEditorAttribute", StringComparison.Ordinal) || string.Equals(name, "HideInEditorAttribute", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string HumanizeIdentifier(string raw) => StudioInspectorWidgets.HumanizeIdentifier(raw);
}
