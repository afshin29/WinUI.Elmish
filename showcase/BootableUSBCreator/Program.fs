open Elmish
open Microsoft.UI
open Microsoft.UI.Xaml
open Microsoft.UI.Xaml.Controls
open Microsoft.UI.Xaml.Media
open Microsoft.UI.Xaml.Media.Animation
open Microsoft.UI.Xaml.Media.Imaging
open global.System
open WinUI.Elmish
open WinUI.Elmish.View

open BootableUSBCreator.Disk
open BootableUSBCreator.IsoAnalysis
open BootableUSBCreator.Views


let mutable appWindow: Window ref = ref null

[<Literal>]
let startupWidth: float = 760.0

type AppView =
    | FileSelectionView of View1.Model
    | DriveSelectionView of View2.Model
    | ConfigurationView of DiskInfo list * View3.Model
    | SummaryView of DiskInfo list * View4.Model

type Model =
    {
        View: AppView
        ViewTransition: Transition
        TransitionOffset: float
        Subtitle: string option
        UserTheme: ElementTheme
    }


type Msg =
    | NoOp
    | ToggleTheme
    | UpdateOffset of float
    | Navigate of AppView
    | View1Msg of View1.Msg
    | View2Msg of View2.Msg
    | View3Msg of View3.Msg
    | View4Msg of View4.Msg


let getTransition offset : Transition =
    EntranceThemeTransition(
        FromHorizontalOffset = offset,
        FromVerticalOffset = 0.0,
        IsStaggeringEnabled = false
    )

let init () =
    let view1Model, view1Cmd = View1.init appWindow startupWidth

    {
        View = FileSelectionView view1Model
        ViewTransition = getTransition startupWidth
        TransitionOffset = startupWidth
        Subtitle = None
        UserTheme = ElementTheme.Dark
    },
    Cmd.batch [
        Cmd.OfFunc.perform
            (fun _ ->
                let iconPath =
                    System.IO.Path.Combine(
                        AppContext.BaseDirectory,
                        "Assets",
                        "app.ico"
                    )

                appWindow.Value.AppWindow.SetIcon(iconPath))
            ()
            (fun _ -> NoOp)
        view1Cmd
    ]


let update msg model =
    match msg with
    | NoOp -> model, Cmd.none

    | ToggleTheme ->
        { model with
            UserTheme = if model.UserTheme = ElementTheme.Dark then ElementTheme.Light else ElementTheme.Dark }
        , Cmd.none
    
    | UpdateOffset width ->
        match model.View with
        | FileSelectionView v1Model ->
            let v1Model, v1Cmd, _ = View1.update (View1.Msg.UpdateOffset width) v1Model
            
            { model with
                View = FileSelectionView v1Model
                TransitionOffset = width },
            Cmd.map View1Msg v1Cmd
            
        | DriveSelectionView v2Model ->
            let v2Model, v2Cmd, _ = View2.update (View2.Msg.UpdateOffset width) v2Model
            
            { model with
                View = DriveSelectionView v2Model
                TransitionOffset = width },
            Cmd.map View2Msg v2Cmd
        
        | _ -> { model with TransitionOffset = width }, Cmd.none

    | View1Msg v1Msg ->
        match model.View with
        | FileSelectionView v1Model ->
            let v1Model, v1Cmd, intent = View1.update v1Msg v1Model
            
            match intent with
            | View1.Intent.NoIntent ->
                { model with View = FileSelectionView v1Model }, Cmd.map View1Msg v1Cmd

            | View1.Intent.StepForward iso ->
                let v2Model, v2Cmd = View2.init iso model.TransitionOffset
                let nextView = DriveSelectionView v2Model

                { model with
                    ViewTransition = getTransition model.TransitionOffset
                    Subtitle = Some <| if iso.Kind.IsWindows then "Windows ISO" else "Linux ISO"},
                Cmd.batch [
                    Cmd.ofMsg (Navigate nextView)
                    Cmd.map View2Msg v2Cmd
                ]

        | _ -> model, Cmd.none

    | View2Msg v2Msg ->
        match model.View with
        | DriveSelectionView v2Model ->
            let v2Model, v2Cmd, intent = View2.update v2Msg v2Model
            
            match intent with
            | View2.Intent.NoIntent ->
                { model with View = DriveSelectionView v2Model }, Cmd.map View2Msg v2Cmd

            | View2.Intent.StepBackward ->
                let v1Model, v1Cmd = View1.initFromIso appWindow model.TransitionOffset v2Model.IsoInfo
                let prevView = FileSelectionView v1Model

                { model with ViewTransition = getTransition (model.TransitionOffset * -1.0) },
                Cmd.batch [
                    Cmd.ofMsg (Navigate prevView)
                    Cmd.map View1Msg v1Cmd
                ]

            | View2.Intent.StepForward (diskList, selected) ->
                let v3Model, v3Cmd = View3.init v2Model.IsoInfo selected
                let nextView = ConfigurationView (diskList, v3Model)

                { model with ViewTransition = getTransition model.TransitionOffset },
                Cmd.batch [
                    Cmd.ofMsg (Navigate nextView)
                    Cmd.map View3Msg v3Cmd
                ]

        | _ -> model, Cmd.none

    | View3Msg v3Msg ->
        match model.View with
        | ConfigurationView (diskList, v3Model) ->
            let v3Model, v3Cmd, intent = View3.update v3Msg v3Model
            
            match intent with
            | View3.Intent.NoIntent ->
                { model with View = ConfigurationView (diskList, v3Model) }, Cmd.map View3Msg v3Cmd

            | View3.Intent.StepBackward ->
                let v2Model, v2Cmd = View2.initFromDisks v3Model.IsoInfo model.TransitionOffset diskList v3Model.Disk
                let prevView = DriveSelectionView v2Model

                { model with ViewTransition = getTransition (model.TransitionOffset * -1.0) },
                Cmd.batch [
                    Cmd.ofMsg (Navigate prevView)
                    Cmd.map View2Msg v2Cmd
                ]

            | View3.Intent.StepForward config ->
                let v4Model, v4Cmd = View4.init v3Model.IsoInfo v3Model.Disk config
                let nextView = SummaryView (diskList, v4Model)

                { model with ViewTransition = getTransition model.TransitionOffset },
                Cmd.batch [
                    Cmd.ofMsg (Navigate nextView)
                    Cmd.map View4Msg v4Cmd
                ]

        | _ -> model, Cmd.none

    | View4Msg v4Msg ->
        match model.View with
        | SummaryView (diskList, v4Model) ->
            let v4Model, v4Cmd, intent = View4.update v4Msg v4Model
            
            match intent with
            | View4.Intent.NoIntent ->
                { model with View = SummaryView (diskList, v4Model) }, Cmd.map View4Msg v4Cmd

            | View4.Intent.StepBackward ->
                let v3Model, v3Cmd = View3.initFromConfig v4Model.IsoInfo v4Model.Disk v4Model.Config
                let prevView = ConfigurationView (diskList, v3Model)

                { model with ViewTransition = getTransition (model.TransitionOffset * -1.0) },
                Cmd.batch [
                    Cmd.ofMsg (Navigate prevView)
                    Cmd.map View3Msg v3Cmd
                ]

        | _ -> model, Cmd.none

    | Navigate appView -> { model with View = appView }, Cmd.none


let view (model: Model) (dispatch: Dispatch<Msg>) =
    mainWindow(
        grid([GridLength.Auto; GridLength(1, GridUnitType.Star)], [GridLength(1, GridUnitType.Star)])
            .onSizeChanged(fun _ args -> dispatch <| UpdateOffset args.NewSize.Width)
            .requestedTheme(model.UserTheme)
            .children([
                titleBar()
                    .title("Bootable USB Creator")
                    .subtitle(model.Subtitle |> Option.toObj)
                    .iconSource(ImageIconSource(ImageSource = BitmapImage(Uri("ms-appx:///Assets/app.ico"))))
                    .config(fun titleBar -> titleBar.Resources["TitleBarExpandedHeight"] <- 32)
                    .rightHeader(
                        button()
                            .onClick(fun _ _ -> dispatch ToggleTheme)
                            .content(
                                fontIcon'(if model.UserTheme = ElementTheme.Dark then "\uE706" else "\uEC46")
                                    .fontSize(16)
                            )
                            .height(32)
                            .cornerRadius(CornerRadius(0))
                            .borderThickness(Thickness(0))
                            .background(SolidColorBrush(Colors.Transparent))
                            .memoizeOn(model.UserTheme)
                    )
                    .memoizeOn((model.Subtitle |> Option.toObj) + model.UserTheme.ToString())

                let (currentView, navKey) =
                    match model.View with
                    | FileSelectionView model -> View1.view model (View1Msg >> dispatch), 1
                    | DriveSelectionView model -> View2.view model (View2Msg >> dispatch), 2
                    | ConfigurationView (_, model) -> View3.view model (View3Msg >> dispatch), 3
                    | SummaryView (_, model) -> View4.view model (View4Msg >> dispatch), 4

                contentControl()
                    .horizontalAlignment(HorizontalAlignment.Stretch)
                    .verticalAlignment(VerticalAlignment.Stretch)
                    .contentTransitions([model.ViewTransition], model.View)
                    .horizontalContentAlignment(HorizontalAlignment.Center)
                    .verticalContentAlignment(VerticalAlignment.Center)
                    .grid_row(1)
                    .content(currentView, navKey)
            ])
    )
        .treatFirstElementAsTitleBar()
        .backdrop(WindowBackdrop.MicaAlt)
        .size(startupWidth |> int, 500)
        .requestedTheme(model.UserTheme)
        .ref(appWindow)


[<EntryPoint; STAThread>]
let main _ =
    Program.mkProgram init update view
    |> App.startSelfContained

    0