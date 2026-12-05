#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Spellmite
{
    internal sealed class SpellLabDraft : IDisposable
    {
        private readonly Dictionary<BuffData, BuffData> buffs = new();
        private readonly Dictionary<(Object Asset, string Field), Object> changes = new();

        internal SpellData Source { get; }
        internal SpellData Spell { get; }
        internal bool HasChanges => changes.Count > 0;
        internal string SharedEffects => string.Join(", ", changes.Keys.Select(key => key.Asset)
            .OfType<BuffData>().Select(buff => buff.name).Distinct().OrderBy(name => name));

        internal SpellLabDraft(SpellData source)
        {
            Source = source;
            Spell = Clone(source);
            var serialized = new SerializedObject(Spell);
            Find(serialized, nameof(SpellData.SelfBuff)).objectReferenceValue = CopyBuff(source.SelfBuff);
            Find(serialized, nameof(SpellData.HitBuff)).objectReferenceValue = CopyBuff(source.HitBuff);
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        internal void Change(Object asset, string field, float value)
        {
            var copy = asset is BuffData buff ? buffs[buff] : (Object)Spell;
            var serialized = new SerializedObject(copy);
            var property = Find(serialized, field);
            if (Read(property) == value) return;

            Write(property, value);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            var key = (asset, field);
            if (Read(Find(new SerializedObject(asset), field)) == value) changes.Remove(key);
            else changes[key] = copy;
        }

        internal bool Save()
        {
            var assets = changes.Keys.Select(key => key.Asset).Distinct().ToArray();
            if (assets.Any(asset => !AssetDatabase.IsOpenForEdit(asset) ||
                new FileInfo(AssetDatabase.GetAssetPath(asset)).IsReadOnly)) return false;

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Save Spell Lab draft");
            int group = Undo.GetCurrentGroup();
            foreach (var asset in assets)
            {
                var serialized = new SerializedObject(asset);
                foreach (var change in changes)
                {
                    if (change.Key.Asset != asset) continue;
                    string field = change.Key.Field;
                    var value = Find(new SerializedObject(change.Value), field);
                    Write(Find(serialized, field), Read(value));
                }
                serialized.ApplyModifiedProperties();
                AssetDatabase.SaveAssetIfDirty(asset);
            }
            Undo.CollapseUndoOperations(group);
            changes.Clear();
            return true;
        }

        public void Dispose()
        {
            Object.Destroy(Spell);
            foreach (var buff in buffs.Values) Object.Destroy(buff);
        }

        private BuffData CopyBuff(BuffData original)
        {
            if (original == null) return null;
            if (!buffs.TryGetValue(original, out var copy)) buffs.Add(original, copy = Clone(original));
            return copy;
        }

        private static T Clone<T>(T original) where T : ScriptableObject
        {
            T copy = Object.Instantiate(original);
            copy.name = original.name;
            copy.hideFlags = HideFlags.DontSave;
            return copy;
        }

        private static SerializedProperty Find(SerializedObject serialized, string field) =>
            serialized.FindProperty($"<{field}>k__BackingField");

        private static float Read(SerializedProperty property) => property.propertyType switch
        {
            SerializedPropertyType.Integer => property.intValue,
            SerializedPropertyType.Boolean => property.boolValue ? 1f : 0f,
            _ => property.floatValue,
        };

        private static void Write(SerializedProperty property, float value)
        {
            switch (property.propertyType)
            {
                case SerializedPropertyType.Integer: property.intValue = Mathf.RoundToInt(value); break;
                case SerializedPropertyType.Boolean: property.boolValue = value > 0f; break;
                default: property.floatValue = value; break;
            }
        }
    }
}
#endif
