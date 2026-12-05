#if UNITY_EDITOR
using System;
using System.Globalization;
using System.Linq;
using GameJam.Localization;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Spellmite
{
    internal sealed class SpellLabPanel
    {
        private static readonly Color Background = new(0.08f, 0.11f, 0.13f, 0.97f);
        private static readonly Color Control = new(0.17f, 0.22f, 0.25f);
        private static readonly Color Accent = new(0.62f, 0.84f, 0.76f);
        private static readonly Color Ink = new(0.92f, 0.95f, 0.94f);

        private readonly RectTransform canvas;
        private readonly TMP_FontAsset font;
        private readonly TMP_DefaultControls.Resources resources;
        private RectTransform settings;
        private RectTransform fields;
        private RectTransform distanceRow;
        private TextMeshProUGUI instructions;
        private TextMeshProUGUI results;
        private TextMeshProUGUI saveStatus;
        private TextMeshProUGUI endlessLabel;
        private TextMeshProUGUI reticle;
        private TMP_Dropdown spellPicker;
        private ScrollRect scroll;
        private Button save;
        private SpellLabDraft shownDraft;
        private float refreshAfter;

        internal bool IsEditingText => EventSystem.current != null &&
            EventSystem.current.currentSelectedGameObject != null &&
            EventSystem.current.currentSelectedGameObject.TryGetComponent(out TMP_InputField input) && input.isFocused;

        internal SpellLabPanel(Transform parent, TMP_FontAsset font)
        {
            this.font = font;
            resources = new TMP_DefaultControls.Resources
            {
                standard = BuiltIn("UISprite"),
                background = BuiltIn("Background"),
                inputField = BuiltIn("InputFieldBackground"),
                knob = BuiltIn("Knob"),
                checkmark = BuiltIn("Checkmark"),
                dropdown = BuiltIn("DropdownArrow"),
                mask = BuiltIn("UIMask"),
            };
            canvas = Node(parent, "SpellLabCanvas");
            canvas.gameObject.AddComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvas.gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = 1f;
            canvas.gameObject.AddComponent<GraphicRaycaster>();
            if (EventSystem.current == null)
            {
                var events = new GameObject("SpellLabEventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
                events.transform.SetParent(parent, false);
            }
        }

        internal void Build(SpellData[] spells, Action<int> spellChanged, Action<int> scenarioChanged,
            Action<int> distanceChanged, Action<bool> endlessChanged, Action reset, Action restore, Action saveDraft, Action resume)
        {
            settings = Node(canvas, "Settings");
            Place(settings, new Vector2(0, 0), new Vector2(0, 1), new Vector2(12, 12), new Vector2(460, -12));
            Paint(settings, Background);
            Vertical(settings, 8, 14);
            Label(settings, Loc.T("lab.title"), 28, 31, Accent);
            spellPicker = Picker(settings, spells.Select(SpellName).ToArray(), 0, spellChanged);
            Picker(settings, new[] { Loc.T("lab.single"), Loc.T("lab.group"), Loc.T("lab.moving"), Loc.T("lab.injured") }, 0, scenarioChanged);
            distanceRow = Node(settings, "Distance");
            SetHeight(distanceRow, 31);
            Horizontal(distanceRow);
            Picker(distanceRow, new[] { "5 m", "10 m", "20 m" }, 1, distanceChanged);
            bool endless = true;
            endlessLabel = ActionButton(distanceRow, Loc.T("lab.endlessOn"), () =>
            {
                endless = !endless;
                endlessLabel.text = Loc.T(endless ? "lab.endlessOn" : "lab.endlessOff");
                endlessChanged(endless);
            }).GetComponentInChildren<TextMeshProUGUI>();

            fields = CreateFieldList(settings);
            var drafts = Node(settings, "DraftActions");
            SetHeight(drafts, 34);
            Horizontal(drafts);
            ActionButton(drafts, Loc.T("lab.restore"), restore);
            save = ActionButton(drafts, Loc.T("lab.save"), saveDraft, true);
            saveStatus = Label(settings, "", 15, 38, Accent);
            var attempt = Node(settings, "AttemptActions");
            SetHeight(attempt, 35);
            Horizontal(attempt);
            ActionButton(attempt, Loc.T("lab.reset"), reset);
            ActionButton(attempt, Loc.T("lab.resume"), resume, true);

            var summary = Node(canvas, "Results");
            Place(summary, Vector2.one, Vector2.one, new Vector2(-360, -149), new Vector2(-12, -12));
            Paint(summary, Background).raycastTarget = false;
            Vertical(summary, 3, 9);
            instructions = Label(summary, "", 15, 20, Accent);
            results = Label(summary, "", 16, 92, Ink);
            results.alignment = TextAlignmentOptions.TopLeft;
            reticle = Label(canvas, "+", 25, 0, Accent);
            reticle.alignment = TextAlignmentOptions.Center;
            Place(reticle.rectTransform, Vector2.one * 0.5f, Vector2.one * 0.5f, -Vector2.one * 14f, Vector2.one * 14f);
        }

        internal void SetSpellIndex(int index) => spellPicker.SetValueWithoutNotify(index);
        internal void SetDistanceVisible(bool visible) => distanceRow.gameObject.SetActive(visible);

        internal void SetOpen(bool open)
        {
            settings.gameObject.SetActive(open);
            reticle.gameObject.SetActive(!open);
            instructions.text = Loc.T(open ? "lab.tuneHint" : "lab.playHint");
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        internal void ShowResults(SpellData spell, int casts, int hits, int targets, float direct, float ticks, float healing,
            float first, float ready, float remaining, bool recovering, float hp, float maxHp, float resistance, float spent, bool hosted)
        {
            if (Time.unscaledTime < refreshAfter) return;
            refreshAfter = Time.unscaledTime + 0.05f;
            string readiness = ready >= 0f ? Loc.T("lab.seconds", ready) : remaining > 0f
                ? Loc.T("lab.cooldownLeft", remaining) : Loc.T(recovering ? "lab.recovering" : "lab.ready");
            if (!hosted) readiness = Loc.T("lab.ejected");
            results.text = $"{SpellName(spell)}   |   {Loc.T("lab.hits", casts, hits, targets)}\n" +
                           $"{Loc.T("lab.damage", direct, ticks, healing)}\n" +
                           $"{Loc.T("lab.timing", first >= 0f ? Loc.T("lab.seconds", first) : "-", readiness)}\n" +
                           Loc.T("lab.body", hp, maxHp, resistance, spent);
        }

        internal void ShowSaveResult(bool success)
        {
            saveStatus.text = Loc.T(success ? "lab.saved" : "lab.readOnly");
            save.interactable = shownDraft.HasChanges;
        }

        internal void ShowFields(SpellLabDraft draft, Action onChanged)
        {
            shownDraft = draft;
            foreach (Transform child in fields)
            {
                child.gameObject.SetActive(false);
                Object.Destroy(child.gameObject);
            }
            scroll.verticalNormalizedPosition = 1f;
            var data = draft.Spell;
            var source = draft.Source;
            void Field(string key, string field, float value, float min, float max, bool whole = false) =>
                Number(key, source, field, value, min, max, whole, onChanged);

            Label(fields, Loc.T("lab.cast"), 17, 24, Accent);
            Field("cooldown", nameof(data.Cooldown), data.Cooldown, 0, 120);
            Field("recovery", nameof(data.CastTime), data.CastTime, 0, 15);
            Field("cost", nameof(data.ResistanceCost), data.ResistanceCost, 0, 1);
            if (data.Kind != SpellKind.Self)
            {
                Field("power", nameof(data.Damage), data.Damage, 0, 10000);
                Field("splash", nameof(data.SplashRadius), data.SplashRadius, 0, 40);
                Field("push", nameof(data.Knockback), data.Knockback, 0, 50);
            }
            if (data.Kind == SpellKind.Projectile)
            {
                Field("speed", nameof(data.Speed), data.Speed, 0.1f, 200);
                Field("lifetime", nameof(data.Lifetime), data.Lifetime, 0.05f, 30);
                Field("gravity", nameof(data.Gravity), data.Gravity, -100, 100);
                Field("radius", nameof(data.Radius), data.Radius, 0.01f, 4);
                Field("shots", nameof(data.Count), data.Count, 1, 24, true);
                Field("spread", nameof(data.SpreadAngle), data.SpreadAngle, 0, 180);
                Field("homing", nameof(data.HomingTurnRate), data.HomingTurnRate, 0, 720);
            }
            if (data.Kind == SpellKind.Barrage)
            {
                Field("waves", nameof(data.Count), data.Count, 1, 24, true);
                Field("delay", nameof(data.BarrageDelay), data.BarrageDelay, 0, 15);
                Field("interval", nameof(data.BarrageInterval), data.BarrageInterval, 0.05f, 10);
            }
            BuffFields("selfEffect", source.SelfBuff, data.SelfBuff, onChanged);
            if (source.HitBuff != source.SelfBuff) BuffFields("hitEffect", source.HitBuff, data.HitBuff, onChanged);
            UpdateDraftStatus();
        }

        private void BuffFields(string key, BuffData source, BuffData data, Action onChanged)
        {
            if (source == null) return;
            string name = Loc.Has(source.NameKey) ? Loc.T(source.NameKey) : source.name;
            Label(fields, Loc.T("lab." + key, name), 17, 26, Accent);
            Number("duration", source, nameof(data.Duration), data.Duration, 0.05f, 60, false, onChanged);
            Number("speedMult", source, nameof(data.SpeedMultiplier), data.SpeedMultiplier, 0, 5, false, onChanged);
            Number("damageMult", source, nameof(data.DamageTakenMultiplier), data.DamageTakenMultiplier, 0, 5, false, onChanged);
            Number("tick", source, nameof(data.HealthPerTick), data.HealthPerTick, -1000, 1000, false, onChanged);
            Number("interval", source, nameof(data.TickInterval), data.TickInterval, 0.05f, 30, false, onChanged);
            bool stunned = data.Stun;
            Button toggle = null;
            toggle = ActionButton(fields, Loc.T(stunned ? "lab.stunOn" : "lab.stunOff"), () =>
            {
                stunned = !stunned;
                toggle.GetComponentInChildren<TextMeshProUGUI>().text = Loc.T(stunned ? "lab.stunOn" : "lab.stunOff");
                shownDraft.Change(source, nameof(data.Stun), stunned ? 1f : 0f);
                UpdateDraftStatus();
                onChanged();
            });
            SetHeight(toggle.GetComponent<RectTransform>(), 27);
        }

        private void Number(string key, Object source, string field, float value, float min, float max, bool whole, Action changed)
        {
            var row = Node(fields, field);
            SetHeight(row, 28);
            Horizontal(row);
            Label(row, Loc.T("lab.field." + key), 17, 28, Ink).gameObject.GetComponent<LayoutElement>().flexibleWidth = 1f;
            var input = TMP_DefaultControls.CreateInputField(resources).GetComponent<TMP_InputField>();
            input.transform.SetParent(row, false);
            var width = input.gameObject.AddComponent<LayoutElement>();
            width.preferredWidth = width.minWidth = 126;
            StyleText(input.textComponent, 17, Ink);
            input.GetComponent<Image>().color = Control;
            input.customCaretColor = true;
            input.caretColor = Ink;
            input.placeholder.gameObject.SetActive(false);
            input.text = value.ToString("0.####", CultureInfo.InvariantCulture);
            var draft = shownDraft;
            input.onEndEdit.AddListener(text =>
            {
                if (input.wasCanceled || !float.TryParse(text.Replace(',', '.'), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out float number) || !float.IsFinite(number))
                {
                    input.SetTextWithoutNotify(value.ToString("0.####", CultureInfo.InvariantCulture));
                    return;
                }
                number = Mathf.Clamp(number, min, max);
                if (whole) number = Mathf.Round(number);
                input.SetTextWithoutNotify(number.ToString("0.####", CultureInfo.InvariantCulture));
                if (number == value) return;
                value = number;
                draft.Change(source, field, number);
                UpdateDraftStatus();
                changed();
            });
        }

        private void UpdateDraftStatus()
        {
            save.interactable = shownDraft.HasChanges;
            string buffs = shownDraft.SharedEffects;
            saveStatus.text = buffs.Length > 0 ? Loc.T("lab.shared", buffs) :
                Loc.T(shownDraft.HasChanges ? "lab.draft" : "lab.original");
        }

        private RectTransform CreateFieldList(Transform parent)
        {
            var area = Node(parent, "Fields");
            area.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
            scroll = area.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.scrollSensitivity = 30f;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            var viewport = Node(area, "Viewport");
            Place(viewport, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            viewport.gameObject.AddComponent<RectMask2D>();
            Paint(viewport, new Color(0f, 0f, 0f, 0.13f));
            var content = Node(viewport, "Parameters");
            Place(content, Vector2.up, Vector2.one, Vector2.zero, Vector2.zero);
            content.pivot = new Vector2(0.5f, 1f);
            Vertical(content, 4, 5);
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = viewport;
            scroll.content = content;
            return content;
        }

        private TMP_Dropdown Picker(Transform parent, string[] options, int selected, Action<int> changed)
        {
            var picker = TMP_DefaultControls.CreateDropdown(resources).GetComponent<TMP_Dropdown>();
            picker.transform.SetParent(parent, false);
            var layout = SetHeight(picker.GetComponent<RectTransform>(), 32);
            layout.flexibleWidth = 1f;
            picker.template.sizeDelta = new Vector2(0, 250);
            picker.GetComponent<Image>().color = Control;
            StyleText(picker.captionText, 18, Ink);
            StyleText(picker.itemText, 16, Color.black);
            picker.ClearOptions();
            picker.AddOptions(options.ToList());
            picker.SetValueWithoutNotify(selected);
            picker.onValueChanged.AddListener(index => changed(index));
            return picker;
        }

        private Button ActionButton(Transform parent, string title, Action clicked, bool primary = false)
        {
            var root = Node(parent, "Button");
            var layout = root.gameObject.AddComponent<LayoutElement>();
            layout.flexibleWidth = 1f;
            var image = Paint(root, primary ? Accent : Control);
            var button = root.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() => clicked());
            var label = Label(root, title, 16, 0, primary ? Background : Ink);
            label.alignment = TextAlignmentOptions.Center;
            Place(label.rectTransform, Vector2.zero, Vector2.one, new Vector2(4, 0), new Vector2(-4, 0));
            return button;
        }

        private TextMeshProUGUI Label(Transform parent, string title, float size, int height, Color color)
        {
            var node = Node(parent, "Label");
            if (height > 0) SetHeight(node, height);
            var text = node.gameObject.AddComponent<TextMeshProUGUI>();
            StyleText(text, size, color);
            text.text = title;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            return text;
        }

        private void StyleText(TMP_Text text, float size, Color color)
        {
            text.font = font;
            text.fontSize = size;
            text.color = color;
            text.raycastTarget = false;
        }

        private static RectTransform Node(Transform parent, string name)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Place(RectTransform node, Vector2 min, Vector2 max, Vector2 offsetMin, Vector2 offsetMax)
        {
            node.anchorMin = min;
            node.anchorMax = max;
            node.offsetMin = offsetMin;
            node.offsetMax = offsetMax;
        }

        private static void Vertical(RectTransform rect, int spacing, int padding)
        {
            var layout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.childControlHeight = layout.childControlWidth = true;
            layout.childForceExpandHeight = false;
            layout.spacing = spacing;
            layout.padding = new RectOffset(padding, padding, padding, padding);
        }

        private static void Horizontal(RectTransform rect)
        {
            var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.childControlHeight = layout.childControlWidth = true;
            layout.childForceExpandHeight = layout.childForceExpandWidth = true;
            layout.spacing = 6f;
        }

        private static LayoutElement SetHeight(RectTransform rect, int height)
        {
            if (!rect.TryGetComponent(out LayoutElement layout)) layout = rect.gameObject.AddComponent<LayoutElement>();
            layout.minHeight = layout.preferredHeight = height;
            return layout;
        }

        private static Image Paint(RectTransform node, Color color)
        {
            var image = node.gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        private static Sprite BuiltIn(string name) => AssetDatabase.GetBuiltinExtraResource<Sprite>($"UI/Skin/{name}.psd");
        private static string SpellName(SpellData spell) => Loc.Has(spell.NameKey) ? Loc.T(spell.NameKey) : spell.name;
    }
}
#endif
