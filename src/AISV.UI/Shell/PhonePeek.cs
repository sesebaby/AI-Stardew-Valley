using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Messenger;
using AISV.Core.Text;
using AISV.Game.Messenger;
using AISV.Game.Npcs;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace AISV.UI.Shell;

/// <summary>屏幕下方滑出的小手机：点一下进那条聊天，右键收起。菜单和过场时先攒着。</summary>
public sealed class PhonePeek
{
	public const string ResidentsThread = "residents-group";

	private const int Width = 216;

	private const int Height = 176;

	private static PhonePeek? _active;

	private readonly MessagePeek _peek = new MessagePeek();

	private readonly MessengerService _messenger;

	private readonly AISV.Game.Group.ResidentsService _residents;

	private string? _lastThread;

	private readonly NpcDirectory _npcs;

	private readonly Action<string?> _open;

	private IInputHelper? _input;

	private Func<ModConfig>? _config;

	public Func<ModConfig>? Config
	{
		get => _config;
		set => _config = value;
	}

	public PhonePeek(MessengerService messenger, AISV.Game.Group.ResidentsService residents, NpcDirectory npcs, Action<string?> open, Func<ModConfig>? config = null)
	{
		_messenger = messenger;
		_npcs = npcs;
		_open = open;
		_residents = residents;
		_config = config;
		messenger.ShowArrival = (npc, text) => OnArrival(new PeekNote(npc, MessengerRules.Preview(text, 60), npc), text, isDirect: true);
		residents.ShowArrival = (speaker, text) => OnArrival(new PeekNote(ResidentsThread, MessengerRules.Preview(text, 60), speaker), text, isDirect: false);
	}

	public void Attach(IModHelper helper)
	{
		_active = this;
		_input = helper.Input;
		helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
		helper.Events.Display.RenderedHud += OnRenderedHud;
		helper.Events.Input.ButtonPressed += OnButtonPressed;
		helper.Events.GameLoop.ReturnedToTitle += (_, _) => _peek.Clear();
		helper.Events.GameLoop.SaveLoaded += (_, _) => _peek.Clear();
	}

	private ModConfig? CurrentConfig => _config?.Invoke();

	private bool IsImmersionActive => CurrentConfig?.ImmersionMode ?? false;

	private NoticeDndMode CurrentDnd => ShellLayout.ParseDndMode(CurrentConfig?.NoticeMode);

	private void OnArrival(PeekNote note, string rawText, bool isDirect)
	{
		_lastThread = note.Thread;
		if (IsImmersionActive)
		{
			return;
		}
		NoticeDndMode dnd = CurrentDnd;
		if (dnd == NoticeDndMode.Off)
		{
			return;
		}
		if (dnd == NoticeDndMode.StrongOnly && !isDirect && !MentionsFarmer(rawText))
		{
			return;
		}
		_peek.Post(note);
	}

	private static bool MentionsFarmer(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		if (text.Contains('@'))
		{
			return true;
		}
		string? farmer = Game1.player?.Name?.Trim();
		return !string.IsNullOrEmpty(farmer) && text.Contains(farmer, StringComparison.OrdinalIgnoreCase);
	}

	private bool IsUnread(string thread) => thread == ResidentsThread ? _residents.Unread > 0 : _messenger.Unread.Contains(thread);

	private int UnreadChats => _messenger.Unread.Count + (_residents.Unread > 0 ? 1 : 0);

	private bool CanShow => Context.IsWorldReady
		&& Game1.activeClickableMenu == null
		&& !Game1.eventUp
		&& !Game1.dialogueUp
		&& Game1.displayHUD
		&& !IsImmersionActive
		&& CurrentDnd != NoticeDndMode.Off;

	private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
	{
		if (!CanShow)
		{
			if ((IsImmersionActive || CurrentDnd == NoticeDndMode.Off) && _peek.IsVisible)
			{
				_peek.Clear();
			}
			return;
		}
		if (_peek.Update(Game1.currentGameTime?.ElapsedGameTime.TotalMilliseconds ?? 16, IsUnread, UnreadChats > 0))
		{
			Game1.playSound("crystal");
		}
	}

	private Rectangle Bounds() => new Rectangle(16, Game1.uiViewport.Height - (int)(Height * _peek.Shown), Width, Height);

	private void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
	{
		if (!CanShow || !_peek.IsVisible || e.Button is not (SButton.MouseLeft or SButton.MouseRight) || !Bounds().Contains(Game1.getMouseX(), Game1.getMouseY()))
		{
			return;
		}
		_input?.Suppress(e.Button);
		if (e.Button == SButton.MouseRight)
		{
			_peek.Dismiss();
			return;
		}
		OpenCurrent();
	}

	/// <summary>进正在提示的那条聊天。</summary>
	public void OpenCurrent()
	{
		string? thread = _peek.Current?.Thread ?? (_lastThread != null && IsUnread(_lastThread) ? _lastThread : _messenger.LatestUnread ?? (_residents.Unread > 0 ? ResidentsThread : null));
		_peek.Dismiss();
		Game1.playSound("smallSelect");
		_open(thread);
	}

	public void Dismiss() => _peek.Dismiss();

	public static void DismissActive() => _active?._peek.Clear();

	public string DebugState => $"{_peek.Phase} {_peek.Current?.Thread}";

	private void OnRenderedHud(object? sender, RenderedHudEventArgs e)
	{
		if (!CanShow || !_peek.IsVisible)
		{
			return;
		}
		SpriteBatch b = e.SpriteBatch;
		Rectangle r = Bounds();
		bool hover = r.Contains(Game1.getMouseX(), Game1.getMouseY());
		Hearth.CastShadow(b, r, 18);
		Hearth.FillRounded(b, r, hover ? Hearth.Timber : Hearth.Bark, 18);
		Hearth.FillRounded(b, new Rectangle(r.Center.X - 22, r.Y + 8, 44, 6), Color.Black * 0.45f, 3);
		Rectangle screen = new Rectangle(r.X + 10, r.Y + 20, r.Width - 20, r.Height - 30);
		Hearth.FillRounded(b, screen, Hearth.Parchment, 10);
		if (_peek.Current is PeekNote note)
		{
			DrawBanner(b, screen, note);
		}
		else
		{
			string count = Tr.Get("peek.unread", "{{n}} 个聊天有新消息", ("n", UnreadChats));
			Hearth.Ink(b, Hearth.Truncate(count, screen.Width - 16, 0.68f), new Vector2(screen.X + 10, screen.Y + 4), Hearth.LeafDeep, 0.68f);
		}
		if (UnreadChats > 0)
		{
			Rectangle dot = new Rectangle(r.Right - 18, r.Y - 6, 22, 22);
			Hearth.FillRounded(b, dot, Hearth.Ember, 11);
			Hearth.InkMiddle(b, Math.Min(UnreadChats, 9).ToString(), dot, Color.White, 0.62f);
		}
	}

	private void DrawBanner(SpriteBatch b, Rectangle screen, PeekNote note)
	{
		string name = _npcs.Names.Display(note.Speaker);
		Hearth.Cameo(b, new Rectangle(screen.X + 8, screen.Y + 8, 44, 44), ShellText.Npc(note.Speaker), name.Length > 0 ? name[..1] : "?");
		int tx = screen.X + 60, w = screen.Right - 8 - tx;
		Hearth.InkBold(b, Hearth.Truncate(name, w, 0.82f), new Vector2(tx, screen.Y + 6), Hearth.Quill, 0.82f);
		Hearth.Ink(b, note.Thread == ResidentsThread ? Tr.Get("peek.residents", "居民群") : Tr.Get("peek.app", "信使"), new Vector2(tx, screen.Y + 32), Hearth.QuillPale, 0.62f);
		int y = screen.Y + 58;
		List<string> lines = Hearth.WrapLines(ShellText.Clean(note.Text), screen.Width - 16, 0.72f);
		for (int i = 0; i < lines.Count && i < 2; i++)
		{
			string line = i == 1 && lines.Count > 2 ? Hearth.Truncate(lines[i] + "……", screen.Width - 16, 0.72f) : lines[i];
			Hearth.Ink(b, line, new Vector2(screen.X + 8, y), Hearth.Quill, 0.72f);
			y += Hearth.LineHeight(0.72f);
		}
	}
}
