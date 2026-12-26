using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace ProceduralRoads;

/// <summary>One host-only loading panel, projected exclusively from the owner's detached snapshots.</summary>
internal static partial class RoadGenerationPanel
{
    private static GameObject? panel;
    private static Hud? hud;
    private static readonly List<TMP_Text> rows = new();
    private static readonly List<RectTransform> barFills = new();
    private static RoadGenerationProgress? shown;
    private static Button? cancel, play;
    private static RectTransform? cancelRect, playRect;
    private static TMP_Text? playText;
    /// <summary>Play now's press guard (FreshPress): a fresh press after it is enabled.</summary>
    private static readonly FreshPress playPress = new();
    private static bool playWasEnabled;
    private static TMP_Text? cancelText, tooltipText, summary, status;
    private static GameObject? tooltip;
    private static bool hovering;
    private static int visibleCount=-1, laidOutCount=-1;
    /// <summary>The height kept for the waiting hint at the foot of the island rows (HintStrip), 0 when none.</summary>
    private static float hintStrip, laidOutStrip=-1;
    private static CanvasGroup? interaction;
    private static RectTransform? viewport, content;
    private static Vector2 layoutSize = new(-1,-1);
    internal static bool OwnsPointer => panel!=null && panel.activeInHierarchy && hud==Hud.instance
        && RoadLifecycleManager.HoldsForGeneration && !VanillaModal;
    private static bool VanillaModal => Menu.IsActive() || Menu.IsVisible() || UnifiedPopup.IsVisible()
        || TextInput.IsVisible() || ZNet.IsPasswordDialogShowing();
    internal static void Synchronize()
    {
        if(!RoadLifecycleManager.HoldsForGeneration || hud==null || hud!=Hud.instance) { Clear(); return; }
        Relayout();
        if(interaction!=null) { interaction.alpha=VanillaModal?0:1; interaction.interactable=!VanillaModal; interaction.blocksRaycasts=!VanillaModal; }
        if(shown!=null && shown.Phase=="Waiting")
        {
            bool logoutWaiting=StagedLogout.Waiting || RoadLifecycleManager.WaitingLeavingInProgress;
            bool playBlocked=StagedLogout.Waiting || RoadLifecycleManager.WaitingLeaving;
            if(cancel!=null) cancel.interactable=CancelEnabled(shown,logoutWaiting);
            if(cancelText!=null) cancelText.text=CancelLabel(shown,RoadLifecycleManager.OperatorRunActive,logoutWaiting);
            if(play!=null)
            {
                bool playInteractable=PlayEnabled(shown) && !playBlocked;
                play.interactable=playInteractable;
                playPress.Enabled(playInteractable,Time.frameCount);
            }
        }
        RefreshTooltip();
    }
    internal static void Clear()
    {
        if(panel!=null) UnityEngine.Object.Destroy(panel);
        panel=null; hud=null; shown=null; cancel=null; play=null; cancelRect=null; playRect=null; playText=null; playWasEnabled=false; playPress.Enabled(false,0); cancelText=null; tooltipText=null; summary=null; status=null; tooltip=null; hovering=false; visibleCount=laidOutCount=-1; hintStrip=0; laidOutStrip=-1; interaction=null; viewport=null; content=null; layoutSize=new Vector2(-1,-1); rows.Clear(); barFills.Clear();
    }
    internal static void Show(Hud owner, RoadGenerationProgress progress)
    {
        if(panel==null || hud!=owner || shown?.RunId!=progress.RunId || rows.Count!=Math.Max(1,progress.Islands.Count))
        {
            Clear();
            var indicator=owner.m_loadingIndicator;
            var canvas=indicator.GetComponentInParent<Canvas>();
            var template=indicator.GetComponentInChildren<TMP_Text>(true);
            if(canvas==null || template==null) return;
            hud=owner;
            panel=new GameObject("Road generation",typeof(RectTransform),typeof(Image),typeof(CanvasGroup),typeof(Canvas),typeof(GraphicRaycaster));
            panel.transform.SetParent(canvas.transform,false);
            interaction=panel.GetComponent<CanvasGroup>();
            interaction.ignoreParentGroups=true;
            panel.GetComponent<Canvas>().overrideSorting=false;
            var rect=(RectTransform)panel.transform;
            rect.anchorMin=new Vector2(.10f,.18f); rect.anchorMax=new Vector2(.90f,.78f);
            rect.offsetMin=rect.offsetMax=Vector2.zero;
            var backing=panel.GetComponent<Image>(); backing.color=new Color(0,0,0,.72f); backing.raycastTarget=false;
            var viewObject=new GameObject("Activity viewport",typeof(RectTransform),typeof(Image),typeof(RectMask2D));
            viewObject.transform.SetParent(panel.transform,false);
            var view=(RectTransform)viewObject.transform;
            viewport=view;
            view.anchorMin=Vector2.zero; view.anchorMax=Vector2.one; view.offsetMin=new Vector2(16,56); view.offsetMax=new Vector2(-16,-46);
            viewObject.GetComponent<Image>().color=Color.clear;
            var buttonObject=new GameObject("Cancel",typeof(RectTransform),typeof(Image),typeof(Button));
            buttonObject.transform.SetParent(panel.transform,false);
            var buttonRect=(RectTransform)buttonObject.transform;
            buttonRect.anchorMin=new Vector2(.25f,0); buttonRect.anchorMax=new Vector2(.75f,0);
            buttonRect.pivot=new Vector2(.5f,0); buttonRect.anchoredPosition=new Vector2(0,10); buttonRect.sizeDelta=new Vector2(0,36);
            var buttonImage=buttonObject.GetComponent<Image>(); buttonImage.color=Color.white;
            cancel=buttonObject.GetComponent<Button>(); cancel.targetGraphic=buttonImage;
            cancel.transition=Selectable.Transition.ColorTint;
            var colors=cancel.colors;
            colors.normalColor=new Color(.25f,.25f,.25f,.95f); colors.highlightedColor=new Color(.50f,.45f,.22f,1);
            colors.pressedColor=new Color(.68f,.56f,.20f,1); colors.selectedColor=colors.highlightedColor;
            colors.disabledColor=new Color(.12f,.12f,.12f,.65f); colors.fadeDuration=.1f; cancel.colors=colors;
            var boundButton=cancel; long boundRun=progress.RunId;
            buttonObject.AddComponent<RoadGenerationHover>().Changed=value=> {
                if(!ReferenceEquals(cancel,boundButton) || RoadLifecycleManager.Progress.RunId!=boundRun) return;
                hovering=value; RefreshTooltip();
            };
            long expectedRun=progress.RunId;
            cancel.onClick.AddListener(()=> {
                string phase=RoadLifecycleManager.Progress.Phase;
                if(phase=="Waiting")
                    RoadLifecycleManager.ReturnToMenuFromWaiting(expectedRun);
                else if(phase=="ReturningToMenu" || phase=="MenuFailed")
                    RoadLifecycleManager.RetryReturnToMenu(expectedRun);
                else RoadLifecycleManager.RequestCancel(expectedRun);
            });
            var label=new GameObject("Label",typeof(RectTransform),typeof(TextMeshProUGUI)); label.transform.SetParent(buttonRect,false);
            var labelRect=(RectTransform)label.transform; labelRect.anchorMin=Vector2.zero; labelRect.anchorMax=Vector2.one; labelRect.offsetMin=labelRect.offsetMax=Vector2.zero;
            cancelText=label.GetComponent<TextMeshProUGUI>(); cancelText.font=template.font; cancelText.fontSharedMaterial=template.fontSharedMaterial;
            cancelText.fontSize=18; cancelText.alignment=TextAlignmentOptions.Center; cancelText.raycastTarget=false;
            cancelText.enableAutoSizing=true; cancelText.fontSizeMin=12; cancelText.fontSizeMax=18;
            cancelRect=buttonRect;
            // Play now (a hosted staged first load only): Cancel's own button styling, focus and input ownership; its press goes
            // through FreshPress and the run it was made for (RoadLifecycleManager.PlayNow refuses any other).
            var playObject=new GameObject("Play now",typeof(RectTransform),typeof(Image),typeof(Button));
            playObject.transform.SetParent(panel.transform,false);
            playRect=(RectTransform)playObject.transform;
            playRect.anchorMin=new Vector2(.52f,0); playRect.anchorMax=new Vector2(.92f,0);
            playRect.pivot=new Vector2(.5f,0); playRect.anchoredPosition=new Vector2(0,10); playRect.sizeDelta=new Vector2(0,36);
            var playImage=playObject.GetComponent<Image>(); playImage.color=Color.white;
            play=playObject.GetComponent<Button>(); play.targetGraphic=playImage; play.transition=Selectable.Transition.ColorTint;
            play.colors=colors; play.interactable=false;
            var boundPlay=play;
            var input=playObject.AddComponent<RoadGenerationPress>();
            input.Down=()=> { if(ReferenceEquals(play,boundPlay)) playPress.PointerDown(Time.frameCount); };
            input.Pressed=pointer=> {
                if(!ReferenceEquals(play,boundPlay) || !boundPlay.IsInteractable() || !playPress.Accepts(Time.frameCount,pointer)) return;
                RoadLifecycleManager.PlayNow(expectedRun);
            };
            var playLabel=new GameObject("Label",typeof(RectTransform),typeof(TextMeshProUGUI)); playLabel.transform.SetParent(playRect,false);
            var playLabelRect=(RectTransform)playLabel.transform; playLabelRect.anchorMin=Vector2.zero; playLabelRect.anchorMax=Vector2.one;
            playLabelRect.offsetMin=new Vector2(6,0); playLabelRect.offsetMax=new Vector2(-6,0);
            playText=playLabel.GetComponent<TextMeshProUGUI>(); playText.font=template.font; playText.fontSharedMaterial=template.fontSharedMaterial;
            playText.alignment=TextAlignmentOptions.Center; playText.raycastTarget=false; playText.textWrappingMode=TextWrappingModes.NoWrap;
            playText.enableAutoSizing=true; playText.fontSizeMin=12; playText.fontSizeMax=18;
            playObject.SetActive(false);
            summary=MakeText("Run summary",panel.transform,template,18,TextAlignmentOptions.Top);
            var summaryRect=(RectTransform)summary.transform; summaryRect.anchorMin=new Vector2(0,1); summaryRect.anchorMax=Vector2.one;
            summaryRect.pivot=new Vector2(.5f,1); summaryRect.offsetMin=new Vector2(12,-40); summaryRect.offsetMax=new Vector2(-12,-8);
            status=MakeText("Generation status",view,template,18,TextAlignmentOptions.Center);
            var statusRect=(RectTransform)status.transform; statusRect.anchorMin=Vector2.zero; statusRect.anchorMax=Vector2.one;
            statusRect.offsetMin=statusRect.offsetMax=Vector2.zero;
            tooltip=new GameObject("Cancel explanation",typeof(RectTransform),typeof(Image)); tooltip.transform.SetParent(panel.transform,false);
            tooltip.GetComponent<Image>().color=new Color(0,0,0,.96f); tooltip.GetComponent<Image>().raycastTarget=false;
            var tipRect=(RectTransform)tooltip.transform; tipRect.anchorMin=new Vector2(.03f,0); tipRect.anchorMax=new Vector2(.97f,0);
            tipRect.pivot=new Vector2(.5f,0); tipRect.anchoredPosition=new Vector2(0,50); tipRect.sizeDelta=new Vector2(0,58);
            var tip=MakeText("Explanation",tipRect,template,15,TextAlignmentOptions.Center);
            var tipTextRect=(RectTransform)tip.transform; tipTextRect.anchorMin=Vector2.zero; tipTextRect.anchorMax=Vector2.one;
            tipTextRect.offsetMin=new Vector2(8,4); tipTextRect.offsetMax=new Vector2(-8,-4); tip.textWrappingMode=TextWrappingModes.Normal;
            tooltipText=tip;
            tip.text=CancelTooltip(progress,RoadLifecycleManager.OperatorRunActive);
            tooltip.SetActive(false);
            var contentObject=new GameObject("Island slots",typeof(RectTransform)); contentObject.transform.SetParent(view,false);
            var area=(RectTransform)contentObject.transform;
            content=area;
            area.anchorMin=new Vector2(0,1); area.anchorMax=Vector2.one; area.pivot=new Vector2(.5f,1);
            area.offsetMin=area.offsetMax=Vector2.zero;
            var scroll=panel.AddComponent<ScrollRect>(); scroll.viewport=view; scroll.content=area;
            scroll.horizontal=false; scroll.vertical=true; scroll.movementType=ScrollRect.MovementType.Clamped; scroll.scrollSensitivity=28;
            int count=Math.Max(1,progress.Islands.Count);
            for(int i=0;i<count;i++)
            {
                var item=new GameObject("Island slot "+(i+1),typeof(RectTransform),typeof(TextMeshProUGUI)); item.transform.SetParent(area,false);
                var text=item.GetComponent<TextMeshProUGUI>(); text.font=template.font; text.fontSharedMaterial=template.fontSharedMaterial;
                text.textWrappingMode=TextWrappingModes.NoWrap; text.raycastTarget=false; text.alignment=TextAlignmentOptions.TopLeft;
                rows.Add(text);
                // A thin bar along the bottom of the row: a dark track and a fill whose width is the settled fraction.
                var track=new GameObject("Progress track",typeof(RectTransform),typeof(Image)); track.transform.SetParent(item.transform,false);
                var trackRect=(RectTransform)track.transform; trackRect.anchorMin=Vector2.zero; trackRect.anchorMax=new Vector2(1,0);
                trackRect.pivot=new Vector2(.5f,0); trackRect.offsetMin=new Vector2(0,2); trackRect.offsetMax=new Vector2(0,6);
                var trackImage=track.GetComponent<Image>(); trackImage.color=new Color(1,1,1,.18f); trackImage.raycastTarget=false;
                var fillObject=new GameObject("Progress fill",typeof(RectTransform),typeof(Image)); fillObject.transform.SetParent(track.transform,false);
                var fill=(RectTransform)fillObject.transform; fill.anchorMin=Vector2.zero; fill.anchorMax=new Vector2(0,1);
                fill.offsetMin=fill.offsetMax=Vector2.zero;
                var fillImage=fillObject.GetComponent<Image>(); fillImage.color=new Color(.85f,.72f,.30f,.95f); fillImage.raycastTarget=false;
                barFills.Add(fill);
            }
        }
        // The owner coalesces activity snapshots; avoid text/mesh allocation on every HUD frame.
        if(ReferenceEquals(shown,progress)) { Synchronize(); return; }
        shown=progress;
        var shownRows=ShownRows(progress);
        visibleCount=shownRows.Count;
        bool logoutWaiting=StagedLogout.Waiting || RoadLifecycleManager.WaitingLeavingInProgress;
        if(cancel!=null) cancel.interactable=CancelEnabled(progress,logoutWaiting);
        if(cancelText!=null) cancelText.text=CancelLabel(progress,RoadLifecycleManager.OperatorRunActive,logoutWaiting);
        if(tooltipText!=null) tooltipText.text=CancelTooltip(progress,RoadLifecycleManager.OperatorRunActive);
        bool stopped=progress.Phase=="ReturningToMenu" || progress.Phase=="MenuFailed";
        string length=progress.TotalKilometres.HasValue ? $"{progress.TotalKilometres:F1} km committed" : "committed length unknown (legacy save)";
        bool starting=StartingRows(progress), waiting=PlayEnabled(progress);
        if(summary!=null) summary.text=waiting ? WaitingSummary(progress) : SummaryPrefix(progress)
            + (progress.Phase==RoadLifecycleManager.LoadingPhase ? $"Loading this world's roads · {(int)progress.ElapsedSeconds}s" : progress.Phase=="Preparing" ? $"Preparing roads · {(int)progress.ElapsedSeconds/60}m {(int)progress.ElapsedSeconds%60:00}s elapsed" : stopped ? "Road generation stopped; unpublished roads discarded." :
            $"{length} · {progress.Completed - progress.Failed}/{progress.Total} islands complete{(progress.Failed > 0 ? $" · {progress.Failed} failed" : "")} · {Count(progress.ActiveIslands.Count,"island","islands")} active · {(int)progress.ElapsedSeconds/60}m {(int)progress.ElapsedSeconds%60:00}s elapsed");
        // The totals under the summary, and the rows below them.
        string? totals=TotalsText(progress);
        if(summary!=null)
        {
            if(totals!=null) summary.text+=$"\n<size=85%>{totals}</size>";
            float strip=totals!=null ? TotalsStrip : 0;
            ((RectTransform)summary.transform).offsetMin=new Vector2(12,-40-strip);
            if(viewport!=null) viewport.offsetMax=new Vector2(-16,-46-strip);
        }
        // While the host waits with the starting area's rows shown, the hint takes a strip at their foot (HintStrip, Relayout
        // lays the rows out above it); otherwise the status line fills the viewport when no row shows, as ever.
        hintStrip=waiting && visibleCount>0 ? HintStrip : 0;
        if(status!=null)
        {
            status.gameObject.SetActive(visibleCount==0 || waiting);
            status.text=waiting ? WaitingHint : progress.Phase=="Generating" ? "Waiting for island work…" : progress.Text;
            var statusRect=(RectTransform)status.transform;
            statusRect.anchorMin=Vector2.zero; statusRect.anchorMax=hintStrip>0 ? new Vector2(1,0) : Vector2.one;
            statusRect.offsetMin=Vector2.zero; statusRect.offsetMax=new Vector2(0,hintStrip);
            status.alignment=hintStrip>0 ? TextAlignmentOptions.Bottom : TextAlignmentOptions.Center;
            status.enableAutoSizing=hintStrip>0; status.fontSizeMin=10; status.fontSizeMax=18;
        }
        ShowFooter(progress);
        for(int i=0;i<rows.Count;i++)
        {
            rows[i].gameObject.SetActive(i<visibleCount);
            if(i>=visibleCount) continue;
            var row=shownRows[i];
            rows[i].text=RowText(row,starting);
            barFills[i].anchorMax=new Vector2(Fraction(row),1);
        }
        if(tooltip!=null) tooltip.transform.SetAsLastSibling();
        laidOutCount=-1; // the row texts were just rewritten: lay out again so a "+N more islands" cell keeps its text
        Synchronize();
    }
    /// <summary>The footer for <paramref name="progress"/> (Footer, CancelShown, CancelEnabled, PlayShown, PlayEnabled): the
    /// left button stays in place (Cancel while building, "Return to menu" once the starting area is ready), Play now beside it
    /// for a hosted staged first load, disabled and saying why until it can be pressed, then in the starting area's colour and
    /// focused when nothing else is (keyboard and controller). Both disable while a logout stops background work.</summary>
    private static void ShowFooter(RoadGenerationProgress progress)
    {
        bool showCancel=CancelShown(progress), showPlay=PlayShown(progress), enabled=PlayEnabled(progress);
        var (cancelAt,playAt)=Footer(showCancel,showPlay);
        if(cancelRect!=null)
        {
            cancelRect.gameObject.SetActive(cancelAt!=null);
            if(cancelAt is { } c) { cancelRect.anchorMin=new Vector2(c.Min,0); cancelRect.anchorMax=new Vector2(c.Max,0); }
            if(cancelAt==null) hovering=false;
        }
        if(playRect==null || play==null) return;
        playRect.gameObject.SetActive(playAt!=null);
        if(playAt is { } p) { playRect.anchorMin=new Vector2(p.Min,0); playRect.anchorMax=new Vector2(p.Max,0); }
        bool playInteractable=enabled && !StagedLogout.Waiting && !RoadLifecycleManager.WaitingLeaving;
        play.interactable=playInteractable;
        playPress.Enabled(playInteractable,Time.frameCount);
        if(playText!=null) playText.text=PlayLabel(progress);
        var colors=play.colors;
        colors.normalColor=enabled ? new Color(PlayReadyFill.R,PlayReadyFill.G,PlayReadyFill.B,PlayReadyFill.A) : cancel!=null ? cancel.colors.normalColor : colors.normalColor;
        play.colors=colors;
        if(playInteractable && !playWasEnabled)
        {
            var events=EventSystem.current;
            if(events!=null && (events.currentSelectedGameObject==null || !events.currentSelectedGameObject.activeInHierarchy))
                events.SetSelectedGameObject(play.gameObject);
        }
        playWasEnabled=playInteractable;
    }
    private static TMP_Text MakeText(string name,Transform parent,TMP_Text template,float size,TextAlignmentOptions alignment)
    {
        var item=new GameObject(name,typeof(RectTransform),typeof(TextMeshProUGUI)); item.transform.SetParent(parent,false);
        var text=item.GetComponent<TextMeshProUGUI>(); text.font=template.font; text.fontSharedMaterial=template.fontSharedMaterial;
        text.fontSize=size; text.alignment=alignment; text.raycastTarget=false; return text;
    }
    private static void RefreshTooltip()
    {
        if(tooltip!=null) tooltip.SetActive(hovering && cancel!=null && cancel.interactable && !VanillaModal
            && shown!=null && (shown.Phase=="Preparing" || shown.Phase=="Generating" || shown.Phase=="Waiting"));
    }
    private static void Relayout()
    {
        if(viewport==null || content==null) return;
        Vector2 size=viewport.rect.size;
        if(size==layoutSize && laidOutCount==visibleCount && laidOutStrip==hintStrip) return;
        layoutSize=size; laidOutCount=visibleCount; laidOutStrip=hintStrip;
        float height=Math.Max(1f,size.y-hintStrip);
        // Recompute from the current viewport: no stale sizing after a resolution/UI-scale change. Every active island
        // fits the viewport; only below the smallest legible size does the last cell become a "+N more islands" line.
        var (fontSize,rowHeight,shown,hidden)=Metrics(height,visibleCount);
        int lines=Math.Max(1,(shown+Columns-1)/Columns);
        content.sizeDelta=new Vector2(0,Math.Max(height,lines*rowHeight));
        for(int i=0;i<visibleCount;i++)
        {
            bool overflow=hidden>0 && i==shown-1;
            rows[i].gameObject.SetActive(i<shown);
            barFills[i].transform.parent.gameObject.SetActive(!overflow);
            if(i>=shown) continue;
            if(overflow) rows[i].text=$"+{hidden} more islands";
            var cell=(RectTransform)rows[i].transform;
            var (column,row)=Cell(i);
            cell.anchorMin=new Vector2(column/(float)Columns,1); cell.anchorMax=new Vector2((column+1)/(float)Columns,1);
            cell.pivot=new Vector2(.5f,1); cell.offsetMin=new Vector2(6,-(row+1)*rowHeight+2); cell.offsetMax=new Vector2(-6,-row*rowHeight);
            rows[i].fontSize=fontSize;
        }
    }

}

/// <summary>Play now's presses as they come: a pointer going down, a pointer's click, a submit (Enter, a controller's submit button)
/// on the selected button. Never Back (no cancel handler). What counts is the panel's FreshPress and the lifecycle's run check.</summary>
internal sealed class RoadGenerationPress : MonoBehaviour, IPointerDownHandler, IPointerClickHandler, ISubmitHandler
{
    internal Action? Down;
    internal Action<bool>? Pressed;
    public void OnPointerDown(PointerEventData eventData) { if(eventData.button==PointerEventData.InputButton.Left) Down?.Invoke(); }
    public void OnPointerClick(PointerEventData eventData) { if(eventData.button==PointerEventData.InputButton.Left) Pressed?.Invoke(true); }
    public void OnSubmit(BaseEventData eventData) => Pressed?.Invoke(false);
}

/// <summary>Only local hover presentation; generation and cancellation remain owned by the lifecycle.</summary>
internal sealed class RoadGenerationHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal Action<bool>? Changed;
    public void OnPointerEnter(PointerEventData eventData) => Changed?.Invoke(true);
    public void OnPointerExit(PointerEventData eventData) => Changed?.Invoke(false);
    private void OnDisable() => Changed?.Invoke(false);
}
