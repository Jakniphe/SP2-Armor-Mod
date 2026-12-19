using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Design;
using Assets.Scripts.Design.UI.PartProperties;
using Assets.Scripts.UI;
using Jundroo.Juicy.Widgets;
using UnityEngine;

namespace ArmorFragments.UI
{
    // The Shell panel: a window of the game's own style that sits against the right edge of the designer's part properties flyout while
    // a mod cannon is selected. Everything about the cannon's shell lives in it; the part properties keep the gun.
    //
    // DesignerSection builds the rows (Begin gives it a builder for the panel's content, Clear empties it) and says whether its own section
    // is showing; the panel is visible only while that section is, the flyout is open (or sliding away) and a mod cannon is selected.
    // It is placed after the frame's animations (LateUpdate), so it stays against the flyout, and it opens and closes with the game's own
    // panel animation (it expands from its top corner and contracts back into it).
    internal static class ShellPanel
    {
        public const string XmlPath = "Mods/ArmorFragments/ShellPanel";
        private const float Gap = 8f;   // screen pixels between the flyout and the panel

        private static ShellPanelScript dialog;
        private static bool wanted;     // rows for the selected cannon have been built into the panel
        private static bool showing;    // the window is shown (or growing), not hidden (or shrinking)
        private static RectTransform flyoutRect;

        private static bool Alive
        {
            get { return dialog != null && !dialog.IsClosed && dialog.Widget != null && dialog.Content != null; }
        }

        // A builder for the panel's content, emptied first (the game's controls already in it stay: they are only put in order again
        // by AdoptGameControls); null when the panel could not be made (the rows then go in the flyout).
        public static PanelBuilder Begin()
        {
            wanted = false;
            if (!EnsureOpen())
            {
                ReturnGameControls();
                return null;
            }
            dialog.ClearContent(IsMoved);
            wanted = true;
            return new PanelBuilder(dialog.Content);
        }

        // No shell rows for this selection: the game's controls go back to the Cannon section.
        public static void Clear()
        {
            wanted = false;
            ReturnGameControls();
            if (Alive) dialog.ClearContent(IsMoved);
        }

        // RELEASE-STRIP-BEGIN
        // The plugin is being unloaded: the game's controls go back to the Cannon section and the window closes.
        public static void Shutdown()
        {
            ReturnGameControls();
            if (Alive) dialog.Close();
            dialog = null;
            flyoutRect = null;
            wanted = false;
            showing = false;
        }
        // RELEASE-STRIP-END

        // ---- The game's own shell controls ----------------------------------------------------------------------------------
        //
        // The game's Cannon section has the shell's Projectile Style, Projectile Velocity, Caliber and Tracer Spacing (its Projectile Type
        // follows the shell's filler on a mod cannon, and is hidden: AmmoCountVisibilityPatch). For a
        // mod cannon those very controls are moved into this panel (they keep everything the game does with them: symmetry, undo, labels),
        // and moved back to their places for any other part. While mod cannons stay selected they stay here.

        private static readonly string[] GameShellProperties =
        {
            "_projectileStyle", "_projectileVelocity", "_velocitySpacer", "_caliberSpacer", "_diameter", "_tracerSpacing",
        };

        private sealed class Moved
        {
            public Widget Control;
            public Widget Home;
            public int Index;
        }

        private static readonly List<Moved> moved = new List<Moved>();

        private static bool IsMoved(Widget widget)
        {
            foreach (Moved entry in moved)
                if (entry.Control == widget) return true;
            return false;
        }

        // The game's generic properties of cannons (one set of controls, shared by every cannon selected).
        public static GenericPartPropertiesScript CannonProperties()
        {
            try
            {
                return PartPropertiesPanelScript.GetPropertiesByType<CannonData>();
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static Widget GameControl(string memberName)
        {
            GenericPartPropertiesScript script = CannonProperties();
            ConfigurableProperty property = script != null ? script.GetProperty(memberName) as ConfigurableProperty : null;
            return property != null ? property.RootWidget : null;
        }

        // Puts the game's shell controls at the end of 'builder's parent (the panel's content), in their order.
        // afterVelocity adds the mod's rows that go right under the game's Projectile Velocity slider.
        public static void AdoptGameControls(PanelBuilder builder, Action<PanelBuilder> afterVelocity = null)
        {
            if (builder == null || !Alive || builder.Parent == null) return;
            foreach (string name in GameShellProperties)
            {
                Widget control = GameControl(name);
                if (control == null || control.Parent == null) continue;
                if (control.Parent != builder.Parent)
                    moved.Add(new Moved { Control = control, Home = control.Parent, Index = control.Index });
                builder.Parent.AddWidget(control);   // already here: to the end, after the header and the ones before it
                if (name == "_projectileVelocity" && afterVelocity != null) afterVelocity(builder);
            }
        }

        // Sets the selected cannon's Projectile Velocity (m/s) as the game's own slider does: on its symmetric copies too, with an undo step,
        // and the slider redrawn. Any value, past the slider's ends too. False if the game's control is not there.
        public static bool SetGameVelocity(float metersPerSecond)
        {
            GenericPartPropertiesScript script = CannonProperties();
            ConfigurableProperty property = script != null ? script.GetProperty("_projectileVelocity") as ConfigurableProperty : null;
            if (property == null || property.CurrentPartModifier == null) return false;
            string text = metersPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var target in property.GetSymmetricModifiers(true))
                target.PartModifier.OnGenericDesignerPropertyChanging(property.Member.Name, text);
            property.SetValue(metersPerSecond, true, true, true);
            foreach (var target in property.GetSymmetricModifiers(true))
                target.PartModifier.OnGenericDesignerPropertyChanged(property.Member.Name, text);
            property.RaiseValueCommitted();
            property.RefreshUI();
            return true;
        }

        private static void ReturnGameControls()
        {
            if (moved.Count == 0) return;
            moved.Sort((a, b) => a.Index.CompareTo(b.Index));   // lowest first, so every one lands at its own place
            foreach (Moved entry in moved)
            {
                try
                {
                    if (entry.Control == null || entry.Home == null) continue;
                    entry.Home.AddWidget(entry.Control);
                    entry.Control.SetIndex(entry.Index);
                }
                catch (Exception e)
                {
                    ArmorFragmentsPlugin.Log.LogWarning("Couldn't put a cannon control back: " + e.Message);
                }
            }
            moved.Clear();
        }

        private static bool EnsureOpen()
        {
            if (Alive) return true;
            dialog = null;
            try
            {
                dialog = Assets.Scripts.Game.Instance.UserInterface.CreateDialog<ShellPanelScript>(XmlPath);
                dialog.Closed += (IDialog d) => { if ((object)d == dialog) dialog = null; };
                showing = true;   // a new window shows itself (PanelDialogScript.Start); Tick hides it if it is not wanted
            }
            catch (Exception e)
            {
                ArmorFragmentsPlugin.Log.LogError("Couldn't open the Shell panel: " + e);
                dialog = null;
            }
            return Alive;
        }

        // Every frame, from DesignerSection.Tick: whether the panel shows. sectionShown: the mod's section in the part properties is visible.
        public static void Tick(bool sectionShown)
        {
            if (dialog == null) return;
            if (!Alive || Designer.Instance == null)
            {
                ReturnGameControls();
                if (Alive) dialog.Close();
                dialog = null;
                wanted = false;
                showing = false;
                return;
            }

            IFlyout flyout = PartPropertiesFlyout();
            RectTransform rect = flyout != null && flyout.Widget != null ? flyout.Widget.transform as RectTransform : null;
            if (rect != null && rect.gameObject.activeInHierarchy)
            {
                flyoutRect = rect;
                Layer(rect);
            }

            // Wanted on screen: rows for a selected mod cannon and the flyout open (not sliding away). The window uses the game's own
            // show and hide animations, so it expands from its top corner (against the flyout's) and contracts back into it.
            bool show = wanted && sectionShown && rect != null && flyout.IsOpen && !flyout.IsClosing && rect.gameObject.activeInHierarchy;
            if (show == showing || dialog.Panel == null) return;
            showing = show;
            if (showing)
            {
                Follow();   // in place before it starts to grow
                dialog.Panel.Show(true);
            }
            else
            {
                dialog.Panel.Hide(null, true);
            }
        }

        // Dialogs are drawn on the game's dialog layer, above all of the designer's UI (tooltips and texts too). The window is drawn with the
        // designer's own UI instead: right after the part properties flyout, so it is above the flyout and below whatever the designer
        // shows over its flyouts.
        private static void Layer(RectTransform flyout)
        {
            RectTransform window = dialog.Panel != null ? dialog.Panel.transform as RectTransform : null;
            Transform layer = flyout.parent;
            if (window == null || layer == null) return;
            if (window.parent != layer)
            {
                window.SetParent(layer, false);
                // Whatever arranges the flyouts must leave the window where Place puts it.
                UnityEngine.UI.LayoutElement free = window.GetComponent<UnityEngine.UI.LayoutElement>();
                if (free == null) free = window.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
                free.ignoreLayout = true;
                Follow();
            }
            int flyoutIndex = flyout.GetSiblingIndex();
            int index = window.GetSiblingIndex();
            if (index != flyoutIndex + 1)
                window.SetSiblingIndex(index < flyoutIndex ? flyoutIndex : flyoutIndex + 1);   // taken out from before it, the flyout moves up one
        }

        // After the frame's animations (ShellPanelScript.LateUpdate): against the flyout, while it is on screen (growing and shrinking too).
        internal static void Follow()
        {
            if (!Alive || flyoutRect == null || dialog.Panel == null || !dialog.Panel.Visible) return;
            Place(flyoutRect);
        }

        private static IFlyout PartPropertiesFlyout()
        {
            try
            {
                Designer designer = Designer.Instance;
                return designer != null && designer.DesignerScript != null && designer.DesignerScript.DesignerUI != null &&
                       designer.DesignerScript.DesignerUI.Flyouts != null
                    ? designer.DesignerScript.DesignerUI.Flyouts.PartProperties : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // The panel's top left corner goes to the flyout's top right corner (plus the gap), in screen space, whatever canvases they are on.
        private static void Place(RectTransform target)
        {
            RectTransform window = dialog.Panel != null ? dialog.Panel.transform as RectTransform : null;
            if (window == null) return;

            Vector2 to = Corner(target, true) + new Vector2(Gap, 0f);
            Vector2 now = Corner(window, false);
            if ((to - now).sqrMagnitude < 0.0001f) return;

            Canvas canvas = window.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            RectTransform parent = window.parent as RectTransform;
            Vector3 worldNow, worldTo;
            if (parent == null ||
                !RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, now, camera, out worldNow) ||
                !RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, to, camera, out worldTo)) return;
            window.position += worldTo - worldNow;
        }

        // Where the window is on screen, in GUI pixels (y down), while any of it shows (growing and shrinking too): the armor view's
        // legend and hover readout, drawn with the immediate-mode GUI on top of all the UI, leave this area alone so the window is over them.
        public static bool GuiRect(out Rect rect)
        {
            rect = default(Rect);
            RectTransform window = Alive && dialog.Panel != null ? dialog.Panel.transform as RectTransform : null;
            if (window == null || !dialog.Panel.Visible || !window.gameObject.activeInHierarchy) return false;
            Vector3[] corners = new Vector3[4];
            window.GetWorldCorners(corners);
            Canvas canvas = window.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            float left = float.MaxValue, right = float.MinValue, low = float.MaxValue, high = float.MinValue;
            foreach (Vector3 corner in corners)
            {
                Vector2 screen = RectTransformUtility.WorldToScreenPoint(camera, corner);
                left = Mathf.Min(left, screen.x); right = Mathf.Max(right, screen.x);
                low = Mathf.Min(low, screen.y); high = Mathf.Max(high, screen.y);
            }
            if (right - left < 1f || high - low < 1f) return false;
            rect = Rect.MinMaxRect(left, Screen.height - high, right, Screen.height - low);
            return true;
        }

        // Screen position of a rect's top right (right = true) or top left corner.
        private static Vector2 Corner(RectTransform rect, bool right)
        {
            Vector3[] corners = new Vector3[4];   // bottom left, top left, top right, bottom right
            rect.GetWorldCorners(corners);
            Canvas canvas = rect.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            return RectTransformUtility.WorldToScreenPoint(camera, corners[right ? 2 : 1]);
        }

        public static XElement BuildLayout()
        {
            string xml = @"
<Xml>
   <Stylesheets>
      <Stylesheet path='Xml/Styles' />
      <Stylesheet>
         <Styles>
            <Style class='shell-dialog' width='440' maxHeightPercent='85' />
         </Styles>
      </Stylesheet>
   </Stylesheets>
   <Widgets>
      <Instance id='shell-dialog' templateId='dialog' class='shell-dialog' contentPadding='7 7 7 7'
                anchor='TopLeft' position='420 -80' script='{SCRIPT}' title='Shell'
                backerVisible='false' buttonRowVisible='false' spacerVisible='false'>
         <Section sectionId='content'>
            <ScrollView fitContentHeight='true' verticalScrollbarVisibility='AutoHideAndExpandViewport'>
               <VerticalLayout id='shell-content' class='vertical-layout'
                               padding='@HalfSpacing @Spacing @HalfSpacing @HalfSpacing' spacing='@Spacing' />
            </ScrollView>
         </Section>
      </Instance>
   </Widgets>
</Xml>";
            return XElement.Parse(xml.Replace("{SCRIPT}", typeof(ShellPanelScript).FullName));
        }
    }

    // The Shell panel's window. It never blocks the designer.
    public class ShellPanelScript : PanelDialogScript
    {
        internal Widget Content { get; private set; }

        public override bool IsModal
        {
            get { return false; }
        }

        public override void OnWidgetInitialized(Widget widget)
        {
            base.OnWidgetInitialized(widget);
            Content = widget.FindWidget("shell-content");
        }

        // Everything in the content except what 'keep' says (the game's own controls, which are only borrowed).
        internal void ClearContent(Func<Widget, bool> keep)
        {
            if (Content == null) return;
            foreach (Widget child in Content.Widgets.ToList())
                if (keep == null || !keep(child)) child.Destroy();
        }

        private void LateUpdate()
        {
            ShellPanel.Follow();
        }
    }
}
