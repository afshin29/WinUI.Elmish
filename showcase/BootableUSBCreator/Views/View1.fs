module BootableUSBCreator.Views.View1

open Elmish
open Microsoft.UI.Xaml
open Microsoft.UI.Xaml.Controls
open Microsoft.Windows.Storage.Pickers
open System
open System.Threading.Tasks
open WinUI.Elmish.View

open BootableUSBCreator.IsoAnalysis
open Shared

let mutable private _appWindow: Window ref = ref null

type IsoState =
    | FileNotSelected
    | AnalyzingIso of path: string
    | ValidIso of IsoInfo
    | InvalidIso of path: string

type Model =
    {
        TransitionOffset: float
        IsoState: IsoState
    }

type Msg =
    | NoOp
    | UpdateOffset of float
    | SelectFile
    | FileSelected of path: string
    | IsoAnalyzed of path: string * IsoInfo option
    | GoNext
    
type Intent =
    | NoIntent
    | StepForward of IsoInfo

let init (appWindow: Window ref) transitionOffset = 
    _appWindow <- appWindow

    {
        TransitionOffset = transitionOffset
        IsoState = FileNotSelected
    },
    Cmd.none

let initFromIso (appWindow: Window ref) transitionOffset isoInfo = 
    _appWindow <- appWindow

    {
        TransitionOffset = transitionOffset
        IsoState = ValidIso isoInfo
    },
    Cmd.none

let update msg model =
    match msg with
    | NoOp -> model, Cmd.none, NoIntent

    | UpdateOffset width ->
        { model with TransitionOffset = width }, Cmd.none, NoIntent
    
    | SelectFile ->
        let picker = FileOpenPicker(
            _appWindow.Value.AppWindow.Id,
            CommitButtonText = "Select"
        )
        picker.FileTypeFilter.Add(".iso")

        let pickTask () = picker.PickSingleFileAsync().AsTask()

        model,
        Cmd.OfTask.perform pickTask () (fun r -> if isNull r then NoOp else FileSelected r.Path),
        NoIntent

    | FileSelected path ->
        { model with IsoState = AnalyzingIso path },
        Cmd.OfTask.either
            (fun path -> Task.Run(fun () -> analyzeIso path))
            path
            (fun iso -> IsoAnalyzed (path, iso))
            (fun _ -> IsoAnalyzed (path, None)),
        NoIntent

    | IsoAnalyzed (path, isoInfo) ->
        let isoState =
            match isoInfo with
            | Some isoInfo -> ValidIso isoInfo
            | None -> InvalidIso path
        
        { model with IsoState = isoState }, Cmd.none, NoIntent

    | GoNext ->
        let intent =
            match model.IsoState with
            | ValidIso iso -> StepForward iso
            | _ -> NoIntent

        model, Cmd.none, intent

let view (model: Model) (dispatch: Dispatch<Msg>) =
    getCard(model.IsoState.IsAnalyzingIso, model.IsoState.IsInvalidIso, [
        getTitleSection("Select your ISO file", "\uF146")

        hstack()
            .spacing(8)
            .center()
            .children([
                textBox()
                    .isReadOnly(true)
                    .text(
                        match model.IsoState with
                        | FileNotSelected -> null
                        | ValidIso { Path = path } | AnalyzingIso path | InvalidIso path -> path
                    )
                    .width(model.TransitionOffset / 2.0)
                    .maxWidth(400)

                button'("Select")
                    .isEnabled(not model.IsoState.IsAnalyzingIso)
                    .onClick(fun _ _ -> dispatch SelectFile)
            ])

        infoBar'(null, "Unknown ISO file", InfoBarSeverity.Error)
            .center()
            .isClosable(false)
            .isOpen(model.IsoState.IsInvalidIso)

        getNextBtn()
            .isEnabled(model.IsoState.IsValidIso)
            .onClick(fun _ _ -> dispatch GoNext)
    ])