module BootableUSBCreator.Views.View4

open Elmish
open Microsoft.UI.Xaml
open Microsoft.UI.Xaml.Controls
open System
open System.Threading
open System.Threading.Tasks
open WinUI.Elmish.View

open BootableUSBCreator.Disk
open BootableUSBCreator.IsoAnalysis
open BootableUSBCreator.Settings
open BootableUSBCreator.Flasher
open Shared


type FlashState =
    | NotStarted
    | Running of FlashProgress
    | Succeeded
    | Failed of string
    | Cancelled

type Model =
    {
        IsoInfo: IsoInfo
        Disk: DiskInfo
        Config: WriteConfig
        FlashState: FlashState
        FlashCts: CancellationTokenSource option
    }

type Msg =
    | StartFlash
    | CancelFlash
    | FlashProgressed of FlashProgress
    | FlashSucceeded
    | FlashFailed of string
    | FlashCancelled
    | GoBack

type Intent =
    | NoIntent
    | StepBackward

let init isoInfo disk config =
    {
        IsoInfo = isoInfo
        Disk = disk
        Config = config
        FlashState = NotStarted
        FlashCts = None
    },
    Cmd.none

let update msg model =
    match msg with
    | StartFlash ->
        let cts = new CancellationTokenSource()

        let job (dispatch: Dispatch<Msg>) =
            Task.Run(fun () ->
                try
                    flash model.IsoInfo model.Disk model.Config (FlashProgressed >> dispatch) cts.Token
                    dispatch FlashSucceeded
                with
                | :? OperationCanceledException -> dispatch FlashCancelled
                | ex -> dispatch (FlashFailed ex.Message))
            |> ignore

        { model with
            FlashState = Running { Phase = Phase.Preparing; Percent = 0.0; BytesDone = 0UL; BytesTotal = 0UL; Message = "Starting..." }
            FlashCts = Some cts },
        Cmd.ofEffect job,
        NoIntent

    | FlashProgressed p ->
        { model with FlashState = Running p }, Cmd.none, NoIntent
    
    | FlashSucceeded ->
        { model with FlashState = Succeeded; FlashCts = None }, Cmd.none, NoIntent
    
    | FlashFailed msg ->
        { model with FlashState = Failed msg; FlashCts = None }, Cmd.none, NoIntent
    
    | FlashCancelled ->
        { model with FlashState = Cancelled; FlashCts = None }, Cmd.none, NoIntent
    
    | CancelFlash ->
        model.FlashCts |> Option.iter (fun c -> c.Cancel())
        
        model, Cmd.none, NoIntent

    | GoBack -> model, Cmd.none, StepBackward

let view (model: Model) (dispatch: Dispatch<Msg>) =
    getCard(model.FlashState.IsRunning, model.FlashState.IsCancelled || model.FlashState.IsFailed, [
        getTitleSection("Summary", "\uF149")
            .visibleIf(model.FlashState.IsNotStarted)

        grid([], [])
            .children([
                vstack()
                    .visibleIf(model.FlashState.IsNotStarted)
                    .horizontalAlignment(HorizontalAlignment.Left)
                    .margin(Thickness(0, 8, 0, 8))
                    .spacing(4)
                    .children([
                        hstack()
                            .spacing(8)
                            .children([
                                textBlock_bodyStrong("ISO:")
                                textBlock'(model.IsoInfo.Path)
                            ])
                
                        hstack()
                            .spacing(8)
                            .children([
                                textBlock_bodyStrong("Drive:")
                        
                                getDiskRow(model.Disk)
                            ])

                        hstack()
                            .spacing(8)
                            .children([
                                textBlock_bodyStrong("Write Mode:")
                                textBlock'(if model.Config.WriteMode.IsExtract then "Extract" else "Raw Copy (dd)")
                            ])

                        hstack()
                            .spacing(8)
                            .children([
                                textBlock_bodyStrong("Verify after write:")
                                textBlock'(if model.Config.VerifyAfterWrite then "Yes" else "No")
                            ])

                        if model.Config.WriteMode.IsExtract then
                            hstack()
                                .spacing(8)
                                .children([
                                    textBlock_bodyStrong("Target:")
                                    textBlock'(model.Config.Target.ToString())
                                ])
                    
                            hstack()
                                .spacing(8)
                                .children([
                                    textBlock_bodyStrong("Partition:")
                                    textBlock'(model.Config.Partition.ToString())
                                ])
                    
                            hstack()
                                .spacing(8)
                                .children([
                                    textBlock_bodyStrong("File System:")
                                    textBlock'(model.Config.FileSystem.ToString())
                                ])
                    
                            hstack()
                                .spacing(8)
                                .children([
                                    textBlock_bodyStrong("Label:")
                                    textBlock'(model.Config.SanitizedLabel)
                                ])
                    ])

                let replacementKey =
                    match model.FlashState with
                    | NotStarted -> 1
                    | Running _ -> 2
                    | Succeeded -> 3
                    | Failed _ -> 4
                    | Cancelled -> 5
            
                contentControl()
                    .visibleIf(not model.FlashState.IsNotStarted)
                    .center()
                    .content(
                        vstack()
                            .spacing(12)
                            .margin(Thickness(0, 32, 0, 32))
                            .children([
                                match model.FlashState with
                                | NotStarted -> ()

                                | Succeeded ->
                                    fontIcon'("\uEC61")
                                        .bindThemeResource(FontIcon.ForegroundProperty, "SystemFillColorSuccessBrush")
                                        .fontSize(48)
                                        .center()

                                    textBlock_title("Done")
                                        .center()

                                | Failed err ->
                                    fontIcon'("\uEB90")
                                        .bindThemeResource(FontIcon.ForegroundProperty, "SystemFillColorCriticalBrush")
                                        .fontSize(48)
                                        .center()

                                    textBlock_title("Failed")
                                        .center()
                                    textBlock'(err)
                                        .center()

                                | Cancelled ->
                                    fontIcon'("\uEB90")
                                        .bindThemeResource(FontIcon.ForegroundProperty, "SystemFillColorCriticalBrush")
                                        .fontSize(48)
                                        .center()

                                    textBlock_title("Cancelled")
                                        .center()

                                | Running progress ->
                                    progressRing()
                                        .bindThemeResource(ProgressRing.BackgroundProperty, "TextFillColorDisabledBrush")
                                        .center()
                                        .value(progress.Percent)
                                        .isIndeterminate(false)
                                        .width(60)
                                        .height(60)

                                    textBlock_title($"%%{progress.Percent |> int}")
                                        .center()

                                    textBlock'($"{progress.Phase} | {progress.Message}")
                                        .center()
                            ]),

                        replacementKey
                    )
            ])

        hstack()
            .center()
            .spacing(8)
            .children([
                button'("Cancel")
                    .visibleIf(model.FlashState.IsRunning)
                    .center()
                    .width(80)
                    .onClick(fun _ _ -> dispatch CancelFlash)

                getBackBtn()
                    .visibleIf(not model.FlashState.IsRunning)
                    .onClick(fun _ _ -> dispatch GoBack)

                button_accent'("Start")
                    .visibleIf(model.FlashState.IsNotStarted)
                    .center()
                    .width(80)
                    .onClick(fun _ _ -> dispatch StartFlash)
            ])
    ])