using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.UI.Persona;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Shell;

/// <summary>村民角色卡：所有能聊天的村民排成格子，标出谁的人设被改写或补充过，点进去编辑。</summary>
internal sealed class CardsPage : ShellPage
{
	/// <param name="Npc">村民的内部名；孩子是记录键。</param>
	private sealed record Entry(string Npc, string Name, PersonaSource Source, CharacterCard? Card, bool Kid = false);

	private readonly Scroller _scroll = new Scroller();

	private readonly TextBox _search = new TextBox(null, null, Game1.smallFont, Hearth.Quill) { textLimit = 20, limitWidth = false };

	private List<Entry> _all = new List<Entry>();

	private readonly List<Entry> _shown = new List<Entry>();

	private readonly List<Action> _tileActions = new List<Action>();

	private string _shownQuery = "\u0001";

	private int _allVersion;

	private int _shownVersion = -1;

	private readonly Action _studioAction;

	private readonly Action _searchFocusAction;

	/// <summary>有角色卡改过了，下次回到列表时重算。</summary>
	public static bool Changed { get; set; }

	private Rectangle _searchBox;

	private Rectangle _view;

	public CardsPage(ShellContext ctx) : base(ctx)
	{
		_searchFocusAction = () => _search.Selected = true;
		_studioAction = () =>
		{
			_search.Selected = false;
			Game1.playSound("smallSelect");
			Host.Push(new PersonaStudioPage(Ctx));
		};
	}

	public override string Title => Tr.Get("cards.title", "村民角色卡");

	public override bool CapturesKeys => _search.Selected;

	public override void Reload()
	{
		if (_all.Count > 0 && !Changed)
		{
			return;
		}
		Changed = false;
		HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (NPC npc in Utility.getAllVillagers().Where(n => n.CanSocialize))
		{
			names.Add(npc.Name);
		}
		_all = names.Select(n =>
		{
			NpcPersona p = Ctx.Npcs.Preview(n, null);
			return new Entry(n, Ctx.Display(n), p.Source, Ctx.Npcs.Cards.Get(n));
		}).OrderByDescending(e => e.Card != null).ThenBy(e => e.Name, StringComparer.CurrentCulture).ToList();
		// 自己家的孩子排在最前面：卡跟着存档走。
		if (Ctx.KidCards != null && Game1.player != null)
		{
			List<Entry> kids = Game1.player.getChildren().Where(c => !string.IsNullOrWhiteSpace(c.Name))
				.Select(c => new Entry(AISV.Game.Social.Kids.Key(c), c.Name, PersonaSource.Generated, Ctx.KidCards.Get(AISV.Game.Social.Kids.Key(c)), Kid: true)).ToList();
			_all.InsertRange(0, kids);
		}
		_allVersion++;
		_shownQuery = "\u0001";
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key)
	{
		if (_search.Selected)
		{
			if (key == Keys.Escape)
			{
				if ((_search.Text ?? "").Length > 0)
				{
					_search.Text = "";
				}
				else
				{
					_search.Selected = false;
				}
			}
			return true;
		}
		return _scroll.PageKeys(key, _view.Height - 80);
	}

	public override void Closed() => _search.Selected = false;

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		const int pad = 28;
		int x = area.X + pad, w = area.Width - pad * 2;
		bool studioOn = Ctx.Config().CustomNpcStudioOn;
		string introText = Tr.Get("cards.intro", "改写或补充村民的人设，所有存档通用；没改过的用默认人设。");
		int rightEdge = x + w;
		if (studioOn)
		{
			string studioLabel = Tr.Get("studio.openBtn", "捏人工作台");
			int studioW = Math.Clamp((int)Hearth.Width(studioLabel, 0.78f) + 32, 128, Math.Max(128, w / 3));
			Rectangle studioBtn = new Rectangle(rightEdge - studioW, area.Y + 12, studioW, 44);
			bool studioHover = Hearth.Hover(studioBtn);
			Hearth.Bordered(b, studioBtn, studioHover ? Hearth.Honey : Hearth.AmberPale, studioHover ? Hearth.LeafDeep : Hearth.Amber, 12, 2);
			Hearth.InkMiddle(b, Hearth.Truncate(studioLabel, studioBtn.Width - 16, 0.78f), studioBtn, Hearth.Quill, 0.78f);
			hits.Add(studioBtn, _studioAction);
			rightEdge = studioBtn.X - 12;
		}
		int availForSearchAndIntro = rightEdge - x;
		bool inlineSearch = availForSearchAndIntro >= 520;
		if (inlineSearch)
		{
			int searchW = studioOn ? Math.Min(260, Math.Max(180, availForSearchAndIntro - 260)) : 320;
			_searchBox = new Rectangle(rightEdge - searchW, area.Y + 12, searchW, 44);
			Hearth.Ink(b, Hearth.Truncate(introText, Math.Max(80, _searchBox.X - x - 14), 0.78f), new Vector2(x, area.Y + 22), Hearth.QuillSoft, 0.78f);
			_view = new Rectangle(area.X, area.Y + 70, area.Width, area.Height - 70);
		}
		else
		{
			Hearth.Ink(b, Hearth.Truncate(introText, Math.Max(80, rightEdge - x - 8), 0.78f), new Vector2(x, area.Y + 22), Hearth.QuillSoft, 0.78f);
			_searchBox = new Rectangle(x, area.Y + 64, w, 44);
			_view = new Rectangle(area.X, area.Y + 116, area.Width, Math.Max(80, area.Height - 116));
		}
		Hearth.Field(b, _searchBox, _search.Selected);
		Hearth.Magnifier(b, new Vector2(_searchBox.X + 20, _searchBox.Center.Y));
		string q = (_search.Text ?? "").Trim();
		Vector2 tp = new Vector2(_searchBox.X + 40, _searchBox.Center.Y - Hearth.LineHeight(0.8f) / 2);
		string searchShown = q.Length == 0 && !_search.Selected ? Tr.Get("cards.search", "搜索村民") : q;
		Hearth.Ink(b, Hearth.Truncate(searchShown, Math.Max(40, _searchBox.Width - 52), 0.8f), tp, q.Length == 0 ? Hearth.QuillPale : Hearth.Quill, 0.8f);
		hits.Add(_searchBox, _searchFocusAction);
		EnsureShown(q);
		Hearth.BeginClip(b, _view);
		const int gap = 16, h = 96;
		int cols = Math.Max(1, (w + gap) / (300 + gap));
		int cw = (w - gap * (cols - 1)) / cols;
		int y0 = _view.Y + 8 - _scroll.Offset;
		for (int i = 0; i < _shown.Count; i++)
		{
			Rectangle r = new Rectangle(x + i % cols * (cw + gap), y0 + i / cols * (h + gap), cw, h);
			if (r.Bottom < _view.Y || r.Y > _view.Bottom)
			{
				continue;
			}
			Entry e = _shown[i];
			Tile(b, r, e);
			hits.Add(r, _tileActions[i], _view);
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, _view, y0 + (_shown.Count + cols - 1) / cols * (h + gap), 12);
	}

	private void EnsureShown(string q)
	{
		if (_shownVersion == _allVersion && string.Equals(_shownQuery, q, StringComparison.Ordinal))
		{
			return;
		}
		_shownVersion = _allVersion;
		_shownQuery = q;
		_shown.Clear();
		_tileActions.Clear();
		for (int i = 0; i < _all.Count; i++)
		{
			Entry e = _all[i];
			if (q.Length == 0 || e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Npc.Contains(q, StringComparison.OrdinalIgnoreCase))
			{
				_shown.Add(e);
				Entry captured = e;
				_tileActions.Add(() =>
				{
					_search.Selected = false;
					Host.Push(captured.Kid ? new CardEditorPage(Ctx, captured.Npc, kidName: captured.Name) : new CardEditorPage(Ctx, captured.Npc));
				});
			}
		}
	}

	private void Tile(SpriteBatch b, Rectangle r, Entry e)
	{
		bool hover = Hearth.Hover(r, _view);
		Hearth.Bordered(b, r, Hearth.Slip, hover ? Hearth.Leaf : e.Card != null ? Hearth.Amber * 0.7f : Hearth.SlipEdge, 12);
		Rectangle av = new Rectangle(r.X + 14, r.Y + 14, 68, 68);
		if (e.Kid)
		{
			Hearth.Cameo(b, av, Game1.getCharacterFromName(e.Name, mustBeVillager: false), e.Name.Length > 0 ? e.Name.Substring(0, 1) : "?");
		}
		else
		{
			Kit.Avatar(b, av, Ctx, e.Npc);
		}
		int tx = av.Right + 14;
		Hearth.InkBold(b, Hearth.Truncate(e.Name, r.Right - tx - 16, 0.88f), new Vector2(tx, r.Y + 16), Hearth.Quill, 0.88f);
		(string label, Color fill, Color ink) = e.Card == null ? (e.Kid ? Tr.Get("cards.kid", "孩子") : SourceName(e.Source), e.Kid ? Hearth.RosePale : Hearth.ParchmentDeep, e.Kid ? Hearth.Rose : Hearth.QuillSoft) : Badge(e.Card);
		Hearth.Tag(b, new Vector2(tx, r.Y + 52), label, fill, ink, 0.66f);
	}

	/// <summary>改过的卡的标签：写了性格是"已改写"，只改了名字是"已改名"，其余是"已补充"。</summary>
	public static (string Label, Color Fill, Color Ink) Badge(CharacterCard card)
	{
		if (card.Replaces)
		{
			return (Tr.Get("cards.replaced", "已改写"), Hearth.AmberPale, Hearth.Amber);
		}
		bool onlyName = string.IsNullOrWhiteSpace(card.Appearance)
			&& string.IsNullOrWhiteSpace(card.Lore)
			&& string.IsNullOrWhiteSpace(card.SocialTags)
			&& string.IsNullOrWhiteSpace(card.Speech);
		return onlyName ? (Tr.Get("cards.renamed", "已改名"), Hearth.RosePale, Hearth.Rose) : (Tr.Get("cards.supplemented", "已补充"), Hearth.LeafPale, Hearth.LeafDeep);
	}

	public static string SourceName(PersonaSource s) => s switch
	{
		PersonaSource.BuiltIn => Tr.Get("cards.src.builtin", "内置人设"),
		PersonaSource.Sve => Tr.Get("cards.src.sve", "SVE 人设"),
		PersonaSource.ContentPack => Tr.Get("cards.src.pack", "内容包人设"),
		PersonaSource.Card => Tr.Get("cards.src.card", "角色卡"),
		_ => Tr.Get("cards.src.generated", "按性格数值生成")
	};
}
