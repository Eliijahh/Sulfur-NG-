using System;
using System.Linq;
using ChillVibes.Sulfur.Framework;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Rules;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SulfurNGPlus.Npc;

internal sealed class BookPanel : NpcServicePanel
{
    private static readonly string[] Names = {
        "Enemy damage", "Enemy health", "Movement speed", "Attack speed", "Enemy density",
        "Elite chance", "Reduced healing", "Boss damage", "Boss health"
    };
    private static readonly string[] Details = {
        "Regular enemies deal 20% more damage.", "Regular enemies gain 20% health.",
        "Enemies move 10% faster.", "Enemies attack 10% faster.",
        "Increase enemy density by 20%.", "Add 10 percentage points to elite chance.",
        "Receive 10% less healing.", "Bosses deal 25% more damage.", "Bosses gain 25% health."
    };
    private static readonly Color Gold = new(1, .8f, .26f), Paper = new(.97f,.93f,.82f),
        Muted = new(.72f,.70f,.64f), Ink = new(.085f,.078f,.088f), Panel = new(.135f,.124f,.13f),
        Highlight = new(.28f,.23f,.13f), Line = new(.33f,.29f,.23f);
    private static readonly Color[] Rarity = {
        Color.white, new(.5f,.91f,.53f), new(.42f,.75f,1), new(.83f,.61f,1), new(1,.62f,.25f)
    };
    private readonly ChurchPanelModel model;
    private readonly int opened = Time.frameCount;
    private int focus, hover = -1;
    private Vector2 scroll, listScroll;
    private float viewport;
    private bool reveal;
    private GUIStyle? style;
    private const int Reset = 14, Progress = 15, Cancel = 16, Apply = 17;

    public BookPanel(ChurchPanelModel model) => this.model = model;
    public override void Dispose() => model.Dispose();

    public override void Tick(NpcServiceContext context)
    {
        if (Time.frameCount > opened && !model.Closed) Input();
        model.Tick();
        if (model.Closed) context.Close();
    }

    private void Input()
    {
        var kb = Keyboard.current;
        var pad = Gamepad.current;
        bool Press(Key key) => kb != null && kb[key].wasPressedThisFrame;
        bool confirm = Press(Key.Enter) || Press(Key.NumpadEnter) || Press(Key.Space) ||
            pad?.buttonSouth.wasPressedThisFrame == true;
        bool up = Press(Key.UpArrow) || pad?.dpad.up.wasPressedThisFrame == true;
        bool down = Press(Key.DownArrow) || pad?.dpad.down.wasPressedThisFrame == true;
        if (model.Checklist)
        {
            if (confirm) model.Queue(BookAction.Back);
            if (up || down) listScroll.y = Mathf.Max(0, listScroll.y + (up ? -52 : 52));
            return;
        }
        bool left = Press(Key.LeftArrow) || pad?.dpad.left.wasPressedThisFrame == true;
        bool right = Press(Key.RightArrow) || pad?.dpad.right.wasPressedThisFrame == true;
        if (Press(Key.Tab) || up || down || (focus >= Reset && (left || right)))
        {
            bool reverse = up || left || (Press(Key.Tab) && kb!.shiftKey.isPressed);
            focus = (focus + (reverse ? Apply : 1)) % (Apply + 1);
            reveal = true;
        }
        else if (focus < 9 && (left || right || confirm))
            model.Queue(left ? BookAction.Remove : BookAction.Add, (Modifier)focus);
        else if (confirm && focus >= Reset) Activate(focus);
    }

    private void Activate(int index)
    {
        focus = index;
        model.Queue(index switch { Reset => BookAction.Reset, Progress => BookAction.Progression,
            Cancel => BookAction.Cancel, _ => BookAction.Apply });
    }

    private static void Fill(Rect rect, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

    private void Text(float x, float y, float w, string value, Color color, int size = 17,
        TextAnchor align = TextAnchor.MiddleLeft, float height = 30)
    {
        var label = style ??= new GUIStyle(GUI.skin.label) { padding = new RectOffset(), wordWrap = true };
        label.fontSize = size;
        label.alignment = align;
        label.normal.textColor = color;
        GUI.Label(new Rect(x,y,w,height), value, label);
    }

    private static void Bar(float x, float y, float width, int value, int max)
    {
        Fill(new Rect(x,y,width,6), Line);
        if (value > 0) Fill(new Rect(x,y,width * value / max,6), Gold);
    }

    private bool Button(float x, float y, float w, string label, bool enabled, bool selected = false, float h = 38)
    {
        var r = new Rect(x,y,w,h);
        bool hot = selected || r.Contains(Event.current.mousePosition);
        Fill(r, hot ? Gold : Line);
        Fill(new Rect(x+2,y+2,w-4,h-4), hot && enabled ? Highlight : Panel);
        Text(x,y,w,label, enabled ? Gold : Muted, 18, TextAnchor.MiddleCenter,h);
        return enabled && GUI.Button(r, GUIContent.none, GUIStyle.none);
    }

    public override void Draw(NpcServiceContext context)
    {
        if (model.Closed) return;
        GUI.enabled = true;
        GUI.contentColor = Color.white;
        GUI.matrix = Matrix4x4.identity;
        Fill(new Rect(0,0,Screen.width,Screen.height),new Color(0,0,0,.76f));
        float scale = Mathf.Min(1.45f, (Screen.width-16)/1000f, (Screen.height-16)/510f);
        if (scale <= 0) return;
        float h = Mathf.Min(750, (Screen.height-16)/scale);
        GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width-1000*scale)/2,(Screen.height-h*scale)/2,0),
            Quaternion.identity, new Vector3(scale,scale,1));
        Fill(new Rect(0,0,1000,h), Ink);
        Fill(new Rect(0,0,1000,4), Gold);
        var d = model.Draft;
        if (context.Icon != null) GUI.DrawTexture(new Rect(25,20,52,52),context.Icon,ScaleMode.ScaleToFit);
        Text(90,18,500,model.Checklist ? "PROGRESSION" : "BOOK OF PENANCE",Gold,27);
        Text(90,48,540,$"NG+{d.Tier}    /    The Penitent",Muted,16);
        Text(645,18,325,$"Sin   {d.Sin} / {d.Cap}",Paper,22,TextAnchor.MiddleRight);
        Bar(645,59,325,d.Sin,d.Cap);
        viewport = h - 244;
        if (reveal && focus < Reset)
        {
            float y = focus < 9 ? 42 + focus*49 : 241 + (focus-9)*34;
            scroll.y = Mathf.Clamp(scroll.y, y+48-viewport, y);
            reveal = false;
        }
        hover = -1;
        var body = new Rect(22,91,956,viewport);
        if (model.Checklist) listScroll = GUI.BeginScrollView(body,listScroll,new Rect(0,0,932,435));
        else scroll = GUI.BeginScrollView(body,scroll,new Rect(0,0,932,490));
        try
        {
            if (model.Checklist) DrawChecklist();
            else { DrawRanks(); DrawRewards(); }
        }
        finally { GUI.EndScrollView(); }

        if (model.Checklist)
        {
            Text(32,h-138,925,ProgressText(),Gold,19);
            if (Button(800,h-61,170,"Back",true,true)) model.Queue(BookAction.Back);
            return;
        }
        Text(32,h-149,938,model.Error.Length > 0 ? model.Error : Description(hover >= 0 ? hover : focus),
            Paper,16,TextAnchor.MiddleLeft,46);
        Text(32,h-101,938,model.HooksReady
            ? "Changes apply on the next expedition: combat, drops, SULF and weapon XP. Weapon quality is a preview."
            : "Expedition hooks unavailable. Rank increases are disabled; remove saved ranks before applying.",Gold,16);
        if (Button(30,h-61,135,"Reset",true,focus==Reset)) Activate(Reset);
        if (Button(180,h-61,185,"Progression",true,focus==Progress)) Activate(Progress);
        if (Button(645,h-61,145,"Cancel",true,focus==Cancel)) Activate(Cancel);
        if (Button(805,h-61,165,"Apply",model.CanApply,focus==Apply)) Activate(Apply);
    }

    private void DrawRanks()
    {
        var draft = model.Draft;
        Text(12,3,180,"SINS",Gold,20);
        Text(253,3,140,"Rank",Muted);
        Text(419,3,80,"Effect",Muted);
        Text(526,3,40,"Sin",Muted);
        foreach (var def in SinSelection.Definitions)
        {
            int i = (int)def.Id, rank = draft.Ranks[i], y = 42+i*49;
            var r = new Rect(0,y,573,45);
            if (r.Contains(Event.current.mousePosition)) hover = i;
            Fill(r, focus == i || hover == i ? Highlight : Panel);
            if (focus == i) Fill(new Rect(0,y,4,45),Gold);
            Text(12,y+7,171,Names[i],Paper);
            if (Button(183,y+5,34,"-",rank > 0,false,35)) { focus=i; model.Queue(BookAction.Remove,def.Id); }
            for (int n=0;n<def.MaxRank;n++)
                Text(225+n*15,y+6,17,n<rank ? "●" : "○", n<rank ? Gold : Muted,16);
            Text(308,y+7,44,$"{rank}/{def.MaxRank}",Paper,16);
            if (Button(353,y+5,34,"+",model.CanAdd(def.Id),false,35)) { focus=i; model.Queue(BookAction.Add,def.Id); }
            string unit = def.Id == Modifier.EliteChance ? "pp" : "%";
            Text(400,y+7,98,$"{draft.EffectPercent(def.Id):+0;-0;0}{unit}",Paper,17,TextAnchor.MiddleCenter);
            Text(515,y+7,49,(rank*def.Cost).ToString(),Gold,17,TextAnchor.MiddleCenter);
        }
    }

    private void DrawRewards()
    {
        var rewards = model.Draft.Rewards;
        const float x = 590;
        Text(x,3,338,"PASSIVE BONUSES",Gold,20);
        void Bonus(int y,string name,decimal amount)
        {
            Text(x,y,205,name,Paper);
            Text(x+215,y,123,$"{amount:+0.##;-0.##;0}%",Paper,17,TextAnchor.MiddleRight);
        }
        Bonus(42,"Item drop rate",rewards.ItemDropPercent);
        Bonus(76,"SULF drops",rewards.SulfPercent);
        Bonus(110,"Rare loot chance",rewards.RareLootPercent);
        Bonus(144,"Weapon XP",rewards.WeaponXpPercent);
        Text(x,196,338,"BLESSINGS",Gold,20);
        for (int i=0;i<5;i++)
        {
            int y=237+i*34;
            var row = new Rect(x-6,y,344,32);
            if (row.Contains(Event.current.mousePosition)) hover = 9+i;
            if (focus == 9+i || hover == 9+i) Fill(row,Highlight);
            Text(x,y,180,((Quality)i).ToString(),Rarity[i]);
            Text(x+205,y,129,$"{rewards.QualityPercent[i]:0.#}%",Rarity[i],17,TextAnchor.MiddleRight);
        }
        Text(x,413,338,$"PROGRESSION   {model.Original.Progress.Cleared.Count}/{Progression.RequiredAreas.Count}",Gold,18);
        Text(x,441,338,ProgressText(),Paper,16,TextAnchor.UpperLeft,48);
    }

    private string ProgressText()
    {
        var d = model.Draft;
        if (d.Tier == SinSelection.MaxTier)
            return model.Original.Progress.Cleared.Count == Progression.RequiredAreas.Count ? "Final tier complete." :
                d.Sin == d.Cap ? "At cap. Final-tier clears at 40 Sin count after Apply." :
                    "Below cap. Clear at 40 Sin to progress toward final-tier completion.";
        var goal = $"NG+{d.Tier+1}";
        return d.Sin == d.Cap ? $"At cap. Eligible for {goal} after Apply." :
            $"Below cap. Clear at {d.Cap} Sin to progress toward {goal}.";
    }

    private string Description(int i)
    {
        if (i < 9)
        {
            var def = SinSelection.Definitions[i];
            string limit = !model.Available(def.Id) ? " Increase unavailable." :
                model.Draft.Ranks[i] == def.MaxRank ? " Maximum rank." :
                !model.CanAdd(def.Id) ? " Insufficient Sin remaining." : "";
            return $"{Names[i]}: {Details[i]}   {def.Cost} Sin per rank.{limit}" +
                (model.Draft.Ranks[i] == 0 ? " No ranks to remove." : "");
        }
        if (i < Reset)
        {
            var w = new WeaponRules((Quality)(i-9));
            return $"{w.Quality}:  +{(w.DamageFactor-1)*100:0}% damage, +{(w.DurabilityFactor-1)*100:0}% max durability. " +
                $"Starts at rank {w.StartingRank}, max rank {w.MaxRank}, +{w.ExtraSlots} unlockable slots.";
        }
        return i switch { Reset => "Clear draft ranks. Area progress stays intact.", Progress => "Review confirmed area clears.",
            Cancel => "Discard changes and close.", _ => model.CanApply ? "Save these ranks for the next expedition." : "Remove unavailable ranks before saving." };
    }

    private void DrawChecklist()
    {
        var cleared = model.Original.Progress.Cleared;
        int count = Progression.RequiredAreas.Count;
        Text(22,12,860,$"Clear every area at {model.Draft.Cap} Sin",Paper,22);
        int i=0;
        foreach (var area in Progression.RequiredAreas)
        {
            int x = 20+(i/5)*456, y = 69+(i%5)*53;
            string name = area switch { Area.HedgeMaze => "Hedge Maze", Area.Fortress => "Shav'wani Fortress",
                Area.Witch => "Beyond the Veil", _ => area.ToString() };
            bool done = cleared.Contains(area);
            Fill(new Rect(x,y,435,46),Panel);
            Text(x+16,y+8,400,(done ? "✓   " : "○   ")+name,done ? Gold : Paper,19);
            i++;
        }
        Bar(22,357,887,cleared.Count,count);
        Text(22,379,380,$"{cleared.Count}/{count} cleared",Paper,19);
        int tier = model.Draft.Tier;
        Text(410,379,499,tier == SinSelection.MaxTier ? "Final tier" :
            $"Next unlock: NG+{tier+1} ({SinSelection.CapFor(tier+1)} Sin)",Gold,19,TextAnchor.MiddleRight);
    }
}
