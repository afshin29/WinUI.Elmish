module Demo.Pages.Timer

open Elmish
open Microsoft.UI.Xaml
open Microsoft.UI.Xaml.Controls
open System
open System.Threading
open WinUI.Elmish.View

type Model =
    {
        Now : DateTime
        Enabled: bool
    }

type Msg =
    | Tick of DateTime
    | ToggleEnabled

let init () =
    {
        Now = DateTime.Now
        Enabled = true
    }
    , Cmd.none

let update msg model =
    match msg with
    | Tick current -> { model with Now = current }, Cmd.none
    | ToggleEnabled -> { model with Enabled = not model.Enabled }, Cmd.none

let timer onTick dispatch =
    let timer = new Timer(
        (fun _ -> dispatch (onTick DateTime.Now)),
        null,
        TimeSpan.Zero,
        TimeSpan.FromSeconds(1L))
    
    timer :> IDisposable

let subscribe model =
    [ if model.Enabled then
        ["timer"], timer Tick ]

let view (model: Model) (dispatch: Dispatch<Msg>) =
    vstack()
        .center()
        .spacing(8)
        .children([
            textBlock_titleLarge(model.Now.ToLongTimeString())
                .center()

            button'(if model.Enabled then "Stop" else "Start")
                .center()
                .onClick(fun _ _ -> dispatch ToggleEnabled)
        ])