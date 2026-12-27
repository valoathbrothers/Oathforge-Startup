using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Source = System.Tuple<System.Func<string[]>, System.Func<string[]>, System.Action>;

namespace OathforgeAdaptive
{
    // Each plugin embeds this file. Share only BCL objects between the two
    // assemblies, on the Unity thread. Neither plugin needs the other installed.
    internal static class Notice
    {
        const string Key = "Oathforge.Adaptive.MainMenu.v1";
        const string Done = "!shown";
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static readonly Dictionary<string,Source> Own = new Dictionary<string,Source>();
        static Dialog current;

        static Dictionary<string,Source> Participants()
        {
            var domain = AppDomain.CurrentDomain;
            var shared = (Dictionary<string,Source>)domain.GetData(Key);
            if (shared == null) domain.SetData(Key, shared = new Dictionary<string,Source>());
            return shared;
        }

        internal static void Register(MonoBehaviour host, string component, Func<string[]> pending,
            Func<string[]> status, Action markShown, Action<string> log)
        {
            try
            {
                if (host == null || (component != "Performance" && component != "Startup")) return;
                var sources = Participants();
                if (sources.ContainsKey(Done) || sources.ContainsKey(component)) return;
                var source = Tuple.Create(pending,status,markShown);
                Own.Add(component,source);
                sources.Add(component,source);
                host.StartCoroutine(Wait(host,sources,component,source,log));
            }
            catch { Unregister(component); Warn(log); }
        }

        internal static void Unregister(string component)
        {
            try
            {
                Source mine, existing;
                if (!Own.TryGetValue(component,out mine)) return;
                Own.Remove(component);
                var sources = Participants();
                if (sources.TryGetValue(component,out existing) && mine == existing) sources.Remove(component);
                if (current != null && current.Owner == mine) current.Close();
            }
            catch { /* A plugin unloading must never disrupt the menu. */ }
        }

        static void Warn(Action<string> log)
        {
            try { log?.Invoke("Oathforge menu notice unavailable. Continue normally and check the local recovery summary."); }
            catch { }
        }

        sealed class Claim
        {
            internal readonly string Component;
            internal string[] Labels { get; private set; }
            internal readonly List<string> Status = new List<string>();
            internal readonly Source Source;

            internal Claim(string name, Source source, string[] pending, Action<string> log)
            {
                Component = name;
                Source = source;
                Labels = (string[])pending.Clone();
                try { Status.AddRange(Lines(source.Item2())); } catch { Warn(log); }
            }

            internal bool Retain(Dictionary<string,Source> sources)
            {
                Source registered;
                if (!sources.TryGetValue(Component,out registered) || registered != Source) return false;
                var live = Source.Item1();
                if (live == null || live.Length == 0 || live.Length > Labels.Length) return false;
                // Recovery emits sorted, distinct labels. Expiry may remove a
                // subset. Never acknowledge a new claim this screen did not show.
                int pos = 0;
                foreach (var label in live)
                {
                    while (pos < Labels.Length && Labels[pos] != label) ++pos;
                    if (pos == Labels.Length) return false;
                    ++pos;
                }
                if (live.Length != Labels.Length) Labels = (string[])live.Clone();
                return true;
            }
        }

        static IEnumerator Wait(MonoBehaviour host, Dictionary<string,Source> sources, string component, Source self, Action<string> log)
        {
            // Called only for sealed, eligible changes. Wait for both plugins
            // and the native menu to settle without reading state every tick.
            int quiet = 0;
            var delay = new WaitForSecondsRealtime(0.5f);
            Source lastPeer = null;
            var claims = new List<Claim>();
            Dialog dialog = null;
            for (int poll = 0; poll < 600; ++poll)
            {
                yield return delay;
                Source owner;
                if (sources.ContainsKey(Done) || !sources.TryGetValue(component,out owner) || owner != self) yield break;
                Source peer;
                sources.TryGetValue(component == "Startup" ? "Performance" : "Startup",out peer);
                if (peer != lastPeer) { quiet = 0; lastPeer = peer; }
                if (component != "Startup" && peer != null) continue;
                try
                {
                    if (!Dialog.Ready()) { quiet = 0; continue; }
                    if (++quiet < 3) continue;
                    // Reserve one presentation attempt, even if UI setup fails.
                    // A failure must not trigger a retry via the other DLL.
                    sources[Done] = null;
                    foreach (string name in new[] {"Startup","Performance"})
                    {
                        Source participant;
                        if (!sources.TryGetValue(name,out participant)) continue;
                        try
                        {
                            var raw = participant.Item1();
                            if (Lines(raw).Count == 0) continue;
                            claims.Add(new Claim(name,participant,raw,log));
                        }
                        catch { Warn(log); }
                    }
                    if (claims.Count == 0) yield break;
                    dialog = new Dialog(host,self,log,Copy.Language());
                    dialog.Show(claims);
                }
                catch
                {
                    sources[Done] = null;
                    Unregister(component);
                    Warn(log);
                    yield break;
                }
                break;
            }
            if (dialog == null) { Unregister(component); yield break; }

            // An external Pop or scene change can remove a popup without
            // invoking its callbacks. Keep the guard only for its lifetime.
            bool acknowledged = false;
            try
            {
                yield return null;
                while (current == dialog)
                {
                    try
                    {
                        bool visible;
                        if (!dialog.Observe(out visible)) yield break;
                        if (visible && !acknowledged)
                        {
                            // One component may expire or unload between Push
                            // and this frame. Narrow this popup in place.
                            bool narrowed = false;
                            for (int i = claims.Count - 1; i >= 0; --i)
                            {
                                var claim = claims[i];
                                int count = claim.Labels.Length;
                                bool keep = false;
                                try { keep = claim.Retain(sources); } catch { Warn(log); }
                                if (!keep) claims.RemoveAt(i);
                                if (!keep || count != claim.Labels.Length) narrowed = true;
                            }
                            if (claims.Count == 0 || current != dialog || !dialog.Confirm(claims,narrowed)) yield break;
                            acknowledged = true;
                            foreach (var claim in claims)
                                try { claim.Source.Item3(); } catch { Warn(log); }
                        }
                    }
                    catch { Warn(log); yield break; }
                    yield return delay;
                }
            }
            finally { if (current == dialog) dialog.Close(); }
        }

        static List<string> Lines(string[] values)
        {
            var result = new List<string>();
            if (values != null) foreach (var value in values)
            {
                if (String.IsNullOrWhiteSpace(value)) continue;
                var text = value.Trim().Replace("<","").Replace(">","").Replace("$","").Replace('\n',' ').Replace('\r',' ');
                if (text.Length > 0) result.Add(text.Length > 78 ? text.Substring(0,77) + "…" : text);
            }
            return result;
        }

        // Valheim's native popup owns rendering, gamepad navigation, UI input
        // and the modal stack. Bind on demand so a changed API cannot prevent
        // either optimization plugin from loading.
        sealed class Dialog
        {
            const string GuardId = "oathforge.adaptive.notice";
            static readonly Type Menu = Type.GetType("FejdStartup, assembly_valheim",true);
            static readonly Type Popup = Type.GetType("UnifiedPopup, assembly_valheim",true);
            static readonly Type Events = Type.GetType("UnityEngine.EventSystems.EventSystem, UnityEngine.UI",true);
            static readonly Type Callback = Popup.Assembly.GetType("PopupButtonCallback",true);
            static readonly string[] Panels = {"m_loading","m_pleaseWait","m_settingsPopup","m_ndaPanel",
                "m_connectionFailedPanel","m_characterSelectScreen","m_newGameVersionPanel","m_playerVersionPanel","m_worldVersionPanel",
                "m_creditsPanel","m_startGamePanel","m_cinematicsMenuList","m_removeWorldDialog","m_removeCharacterDialog"};
            static object Field(object target,string name) => target.GetType().GetField(name,Flags).GetValue(target);
            static object Property(Type type,object target,string name) => type.GetProperty(name,Flags).GetValue(target,null);
            static object Call(string name) => Popup.GetMethod(name,Flags,null,Type.EmptyTypes,null).Invoke(null,null);
            static object Handler => Popup.GetField("instance",Flags).GetValue(null);
            static object EventSystem => Property(Events,null,"current");
            static MonoBehaviour MenuInstance => (MonoBehaviour)Property(Menu,null,"instance");
            static object Top(object handler)
            {
                var stack = (ICollection)Field(handler,"popupStack");
                return stack.Count == 0 ? null : stack.GetType().GetMethod("Peek").Invoke(stack,null);
            }
            static bool Active(object menu,string name)
            {
                var go = (GameObject)Field(menu,name);
                return go != null && go.activeInHierarchy;
            }

            static bool AtMenu(MonoBehaviour menu)
            {
                return menu != null && Active(menu,"m_mainMenu") && Active(menu,"m_menuList") &&
                    !(bool)Field(menu,"m_startingWorld") && !(bool)Field(menu,"m_autoConnectionInProgress");
            }

            internal static bool Ready()
            {
                var menu = MenuInstance;
                if (!AtMenu(menu)) return false;
                if (!(bool)Call("IsAvailable") || (bool)Call("WasVisibleThisFrame") || Top(Handler) != null || EventSystem == null) return false;
                foreach (string name in Panels) if (Active(menu,name)) return false;
                var eula = Field(menu,"m_eulaWindow");
                if (eula != null && (bool)eula.GetType().GetMethod("IsWindowActive",Flags).Invoke(eula,null)) return false;
                foreach (Component button in (Array)Field(menu,"m_menuButtons"))
                    if (button != null && button.gameObject.activeInHierarchy &&
                        (bool)button.GetType().GetMethod("IsInteractable",Flags).Invoke(button,null)) return true;
                return false;
            }

            internal readonly Source Owner;
            readonly MonoBehaviour menu = MenuInstance;
            readonly object handler = Handler, events = EventSystem;
            readonly MonoBehaviour host;
            readonly Action<string> log;
            readonly Copy copy;
            readonly List<string> lines = new List<string>();
            readonly GameObject previous;
            readonly MethodInfo keyboard = Menu.GetMethod("UpdateKeyboard",Flags,null,Type.EmptyTypes,null);
            readonly MethodInfo guard = typeof(Dialog).GetMethod("AllowKeyboard",Flags);
            Harmony patch;
            object shown;
            string left, title, message;
            bool closing, covered, narrowed, confirmed, requestedDetails;

            internal Dialog(MonoBehaviour presenter, Source owner, Action<string> logger, Copy language)
            {
                host = presenter; Owner = owner; log = logger; copy = language;
                previous = (GameObject)Property(Events,events,"currentSelectedGameObject");
            }

            bool Owns(object page) => page != null && page == shown && Handler == handler && Top(handler) == page;

            bool HasGuard()
            {
                var info = Harmony.GetPatchInfo(keyboard);
                if (info != null)
                    foreach (var prefix in info.Prefixes)
                        if (prefix.owner == GuardId && prefix.PatchMethod == guard) return true;
                return false;
            }

            internal bool Observe(out bool visible)
            {
                visible = false;
                if (host == null || menu != MenuInstance || !AtMenu(menu) || handler != Handler || events != EventSystem ||
                    !(bool)Call("IsVisible") || !HasGuard()) return false;
                if (!Owns(shown))
                {
                    // Do not edit or dismiss a different mod's popup. Its
                    // removal will recreate our buttons with default labels.
                    covered = true;
                    foreach (var page in (ICollection)Field(handler,"popupStack")) if (page == shown) return true;
                    return false;
                }
                visible = true;
                Refresh(covered);
                covered = false;
                return true;
            }

            // FejdStartup also dispatches Return directly to the underlying
            // Start button. Suppress that one handler only while we own top.
            static bool AllowKeyboard()
            {
                try { return current == null || current.menu != MenuInstance || !current.Owns(current.shown) || !(bool)Call("IsVisible"); }
                catch { return true; }
            }

            void Compose(List<Claim> claims)
            {
                lines.Clear();
                lines.Add(copy.Restart);
                var names = new List<string>();
                foreach (var claim in claims)
                {
                    names.Add(claim.Component);
                    foreach (string label in Lines(claim.Labels)) lines.Add(claim.Component + " · " + label);
                }
                var seen = new HashSet<string>();
                foreach (var claim in claims)
                    foreach (string row in claim.Status)
                    {
                        if (row.EndsWith(" - next launch",StringComparison.Ordinal) || !seen.Add(row)) continue;
                        if (seen.Count == 1) lines.Add(copy.Status);
                        lines.Add(row);
                    }
                title = "Oathforge " + String.Join(" + ",names.ToArray());
                message = (names.Count > 1 ? copy.Both : names[0] == "Startup" ? copy.Startup : copy.Performance)
                    + "\n" + copy.Message;
            }

            internal bool Confirm(List<Claim> claims,bool changed)
            {
                if (!Owns(shown) || !(bool)Call("IsVisible")) return false;
                if (changed)
                {
                    Compose(claims);
                    narrowed = true;
                    Refresh(false);
                }
                confirmed = true;
                if (requestedDetails) Click(shown,0);
                return current == this && Owns(shown);
            }

            internal void Show(List<Claim> claims)
            {
                if (keyboard == null || keyboard.ReturnType != typeof(void) || keyboard.IsStatic ||
                    keyboard.IsGenericMethod || keyboard.GetMethodBody() == null) throw new MissingMethodException();
                var existing = Harmony.GetPatchInfo(keyboard);
                if (existing != null && existing.Owners.Count != 0)
                    throw new InvalidOperationException("Menu keyboard handler already patched.");
                bool key = false, submit = false, start = false;
                foreach (var instruction in PatchProcessor.GetOriginalInstructions(keyboard,null))
                {
                    var called = instruction.operand as MethodInfo;
                    if (called == null || called.DeclaringType == null) continue;
                    if (called.Name == "GetKeyDown" && called.DeclaringType.Name == "ZInput") key = true;
                    if (called.Name == "OnSubmit" && called.DeclaringType.FullName == "UnityEngine.UI.Button") submit = true;
                    if (called.Name == "OnStartGame" && called.DeclaringType == Menu) start = true;
                }
                if (!key || !submit || !start || Popup.GetMethod("Pop",Flags,null,Type.EmptyTypes,null) == null)
                    throw new MissingMethodException();
                current = this;
                patch = new Harmony(GuardId);
                patch.Patch(keyboard,prefix:new HarmonyMethod(guard));
                if (!HasGuard()) throw new InvalidOperationException();
                Compose(claims);
                Open(title,message,0);
            }

            Delegate Bind(Action action) => Delegate.CreateDelegate(Callback,action.Target,action.Method);
            void Open(string title,string text,int next)
            {
                object page = null;
                var close = Bind(() => Click(page,-1));
                if (next >= 0)
                {
                    var more = Bind(() => Click(page,next));
                    page = Activator.CreateInstance(Popup.Assembly.GetType("YesNoPopup",true),title,text,close,more,false,true);
                }
                else page = Activator.CreateInstance(Popup.Assembly.GetType("WarningPopup",true),title,text,close,false);
                shown = page;
                Popup.GetMethod("Push",Flags).Invoke(null,new[] {page});
                if (!Owns(page) || !(bool)Call("IsVisible")) throw new InvalidOperationException();
                left = next < 0 ? null : next == 0 ? copy.Details : copy.More;
                Refresh(true);
            }

            void Refresh(bool focus)
            {
                // A covering dialog can cause the native popup to recreate
                // the original text. Keep only the surviving claims visible.
                if (narrowed)
                {
                    Label("headerText",title);
                    Label("bodyText",message);
                }
                if (left != null)
                {
                    focus |= Label("buttonRightText",copy.Continue);
                    focus |= Label("buttonLeftText",left);
                }
                if (focus) Call("SetFocus");
            }

            bool Label(string field,string text)
            {
                var caption = Field(handler,field);
                var property = caption.GetType().GetProperty("text");
                if ((string)property.GetValue(caption,null) == text) return false;
                property.SetValue(caption,text,null);
                return true;
            }

            void Click(object page,int offset)
            {
                try
                {
                    if (closing || !Owns(page)) return;
                    if (offset < 0)
                    {
                        // Keep Return from reaching Start in this same frame if
                        // EventSystem ran before FejdStartup.UpdateKeyboard.
                        closing = true;
                        host.StartCoroutine(Dismiss(page));
                        return;
                    }
                    if (!confirmed) { requestedDetails = true; return; }
                    Call("Pop");
                    shown = null;
                    narrowed = false;
                    if (Top(handler) != null || Handler != handler) { Close(); return; }
                    int count = Math.Min(6,lines.Count-offset);
                    Open("Oathforge · " + copy.Details,String.Join("\n",lines.GetRange(offset,count).ToArray()),
                        offset+count < lines.Count ? offset+count : -1);
                }
                catch { Close(); Warn(log); }
            }

            IEnumerator Dismiss(object page)
            {
                yield return null;
                try
                {
                    if (Owns(page)) Close();
                    else closing = false;
                }
                catch { Close(); Warn(log); }
            }

            internal void Close()
            {
                try
                {
                    if (Owns(shown)) Call("Pop");
                    if (menu == MenuInstance && AtMenu(menu) && Handler == handler && Top(handler) == null && EventSystem == events)
                    {
                        var selected = (GameObject)Property(Events,events,"currentSelectedGameObject");
                        bool ours = selected == null || !selected.activeInHierarchy;
                        if (!ours) foreach (var field in new[] {"buttonRight","buttonLeft","buttonCenter"})
                            if (((Component)Field(handler,field)).gameObject == selected) { ours = true; break; }
                        if (ours)
                        {
                            var restore = previous != null && previous.activeInHierarchy ? previous : null;
                            Events.GetMethod("SetSelectedGameObject",new[] {typeof(GameObject)}).Invoke(events,new object[] {restore});
                        }
                    }
                }
                catch { Warn(log); }
                finally
                {
                    if (current == this) current = null;
                    try { if (patch != null && HasGuard()) patch.Unpatch(keyboard,guard); }
                    catch { Warn(log); }
                    patch = null;
                }
            }
        }

        sealed class Copy
        {
            internal string Message, Continue, Details, More, Restart, Status, Startup, Performance, Both;
            internal static Copy Language()
            {
                string language = "";
                try
                {
                    var type = Type.GetType("Localization, assembly_guiutils",true);
                    var instance = type.GetProperty("instance",Flags).GetValue(null,null);
                    language = (string)type.GetMethod("GetSelectedLanguage",Flags).Invoke(instance,null);
                }
                catch { /* English fallback */ }
                switch (language)
                {
                    case "German": return new Copy { Continue="Weiterspielen", Details="Details", More="Weiter", Restart="Nach Neustart",
                        Status="Aktueller Stand", Startup="Optimierungen für den Start sind bereit.", Performance="Optimierungen für das Spiel sind bereit.", Both="Optimierungen für Start und Spiel sind bereit.",
                        Message="Deine Mods haben sich geändert. Starte Valheim wie gewohnt neu, um die Optimierungen zu aktivieren. Du kannst jetzt weiterspielen." };
                    case "Spanish": return new Copy { Continue="Seguir jugando", Details="Ver detalles", More="Siguiente", Restart="Tras reiniciar",
                        Status="Estado actual", Startup="Mejoras de inicio listas.", Performance="Mejoras de rendimiento listas.", Both="Mejoras de inicio y rendimiento listas.",
                        Message="Tus mods han cambiado. Reinicia Valheim desde tu lanzador habitual para aplicar las mejoras. Puedes seguir jugando ahora." };
                    case "French": return new Copy { Continue="Continuer", Details="Détails", More="Suite", Restart="Après redémarrage",
                        Status="État actuel", Startup="Optimisations du démarrage prêtes.", Performance="Optimisations du jeu prêtes.", Both="Optimisations du démarrage et du jeu prêtes.",
                        Message="Tes mods ont changé. Relance Valheim comme d’habitude pour activer les optimisations. Tu peux aussi continuer à jouer." };
                    default: return new Copy { Continue="Continue playing", Details="View details", More="Next", Restart="Ready after restart",
                        Status="Current status", Startup="Startup optimizations are ready.", Performance="Gameplay optimizations are ready.", Both="Startup and gameplay optimizations are ready.",
                        Message="Your mods changed. Restart Valheim through your usual launcher to apply the optimizations. You can keep playing and restart later." };
                }
            }
        }
    }
}
