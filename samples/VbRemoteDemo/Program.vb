Imports System.Net.Http
Imports System.Threading
Imports OesLeakMonitor.RemoteClient

' OES Leak Monitor — Remote API demo (VB.NET, .NET Framework 4.8).
'
' Without --run it only reads: the status, the stored Golden Runs, and the events until Enter.
' With --run it runs the leak-check flow: connect, start, (capture a Golden Run with
' --capture), watch the events, acknowledge an alarm if one is latched, stop.
'
'   VbRemoteDemo [--url http://localhost:5180/] [--token <token>] [--run]
'                [--capture <name> [--seconds 60] [--replace]] [--watch <seconds>]
'
' The token can also come from the OESLM_REMOTE_TOKEN environment variable. Commands need the
' App's Control switched to Remote on its Monitor tab; until then every command answers
' 409 NotInRemoteMode, and this demo says so.
Module Program

    Function Main(args As String()) As Integer
        Try
            Return RunAsync(Options.Parse(args)).GetAwaiter().GetResult()
        Catch ex As ArgumentException
            Console.Error.WriteLine(ex.Message)
            Return 2
        End Try
    End Function

    Private Async Function RunAsync(o As Options) As Task(Of Integer)
        Using http As New HttpClient() With {.Timeout = TimeSpan.FromSeconds(40)}
            ' A command waits up to 30 s for its effect, so the timeout is longer than that.
            Dim client As New OesRemoteClient(New Uri(o.Url), http) With {.Token = o.Token}

            Dim status As StatusDto
            Try
                status = Await client.GetStatusAsync()
            Catch ex As HttpRequestException
                Console.Error.WriteLine($"No App at {o.Url}: {ex.Message}")
                Console.Error.WriteLine("Is OES Leak Monitor running, with the Remote API enabled on its Configuration tab?")
                Return 1
            End Try
            PrintStatus("Status", status)

            Dim runs = Await client.GetGoldenRunsAsync()
            Console.WriteLine($"Golden Runs: {runs.Runs.Count} stored, active = {If(runs.Active, "(none)")}")
            For Each r In runs.Runs
                Console.WriteLine($"  {r.Name,-24} captured {r.Captured}  {r.Baselines} baseline(s)")
            Next

            ' Events arrive on a background task for as long as the demo runs. The client
            ' reconnects by itself and resumes where it left off (Last-Event-ID).
            Dim captureDone As New TaskCompletionSource(Of GoldenRunCaptureResultDto)()
            Using stopListening As New CancellationTokenSource()
                Dim listening = client.ListenAsync(
                    Sub(e) OnEvent(e, captureDone), includeSamples:=False, cancellationToken:=stopListening.Token)

                Dim exitCode = 0
                If o.Run Then
                    exitCode = Await RunFlowAsync(client, o, captureDone)
                Else
                    Console.WriteLine("Read-only (no --run). Watching events - press Enter to stop.")
                    Await Task.Run(Sub() Console.ReadLine())
                End If

                stopListening.Cancel()
                Await listening
                Return exitCode
            End Using
        End Using
    End Function

    ''' <summary>The leak-check flow. Every command returns once its effect shows in the App,
    ''' so the next one can follow at once; a refusal is a RemoteApiException with a stable code.</summary>
    Private Async Function RunFlowAsync(client As OesRemoteClient, o As Options,
                                        captureDone As TaskCompletionSource(Of GoldenRunCaptureResultDto)) As Task(Of Integer)
        Try
            PrintStatus("Connect", Await client.ConnectAsync())
            PrintStatus("Start", Await client.StartAcquisitionAsync())

            If o.CaptureName IsNot Nothing Then
                ' 202: the capture has begun. Its outcome arrives as goldenRunCaptureFinished.
                Await client.CaptureGoldenRunAsync(o.CaptureName, o.Seconds,
                                                   If(o.Replace, RemoteOnLoss.Replace, RemoteOnLoss.KeepOld))
                Console.WriteLine($"Capturing '{o.CaptureName}' - waiting for the result...")
                Dim limit = TimeSpan.FromSeconds(If(o.Seconds, 600) * 3 + 60)
                Dim finished = Await Task.WhenAny(captureDone.Task, Task.Delay(limit))
                If finished IsNot captureDone.Task Then
                    Console.WriteLine("No result in time; cancelling the capture.")
                    Await client.CancelGoldenRunCaptureAsync()
                End If
            End If

            Console.WriteLine($"Watching for {o.WatchSeconds} s...")
            Await Task.Delay(TimeSpan.FromSeconds(o.WatchSeconds))

            Dim now = Await client.GetStatusAsync()
            If now.OverallLevel = "Alarm" Then
                ' A real program would decide here; the demo acknowledges so it ends clean.
                PrintStatus("Acknowledge", Await client.AcknowledgeAlarmAsync())
            End If

            PrintStatus("Stop", Await client.StopAcquisitionAsync())
            Return 0
        Catch ex As RemoteApiException When ex.Code = RemoteErrorCodes.NotInRemoteMode
            Console.Error.WriteLine("The App is in Local control. Switch it to Remote on its Monitor tab (Engineer+), then run again.")
            Return 3
        Catch ex As RemoteApiException When ex.Code = RemoteErrorCodes.Unauthorized
            Console.Error.WriteLine("Wrong or missing token: copy it from the App's Configuration tab (Remote API token).")
            Return 3
        Catch ex As RemoteApiException
            Console.Error.WriteLine($"Refused: {ex.StatusCode} {ex.Code}: {ex.Message}")
            If ex.Status IsNot Nothing Then PrintStatus("App now", ex.Status)
            Return 4
        End Try
    End Function

    Private Sub OnEvent(e As RemoteEvent, captureDone As TaskCompletionSource(Of GoldenRunCaptureResultDto))
        Select Case e.Type
            Case RemoteEventTypes.AlarmLevelChanged
                Dim a = e.DataAs(Of AlarmLevelChangedEvent)()
                Console.WriteLine($"[{e.Id}] {e.Source} alarm {a.OldLevel} -> {a.NewLevel}" &
                                  If(a.Ratios.Count = 0, "", ": " & String.Join(", ", a.Ratios.Select(Function(r) r.Name))))
            Case RemoteEventTypes.GoldenRunCaptureFinished
                Dim r = e.DataAs(Of GoldenRunCaptureResultDto)()
                Console.WriteLine($"[{e.Id}] capture '{r.Name}': stored={r.Stored}, {r.Baselines} baseline(s)" &
                                  If(r.OnLoss Is Nothing, "", $", onLoss={r.OnLoss}") &
                                  If(r.Rejected.Count = 0, "", $", {r.Rejected.Count} ratio(s) without a baseline"))
                captureDone.TrySetResult(r)
            Case RemoteEventTypes.BatchCompleted
                Dim b = e.DataAs(Of BatchDto)()
                Console.WriteLine($"[{e.Id}] batch {b.Index} done, {b.Steps.Count} step(s)")
            Case RemoteEventTypes.Fault
                Dim f = e.DataAs(Of FaultEvent)()
                Console.WriteLine($"[{e.Id}] fault {f.Fault} {If(f.Set, "SET", "cleared")} {f.Detail}")
            Case RemoteEventTypes.Resync
                ' The demo was away longer than the App keeps events: re-read the status.
                Console.WriteLine($"[resync] some events were missed - re-read /status")
            Case Else
                Console.WriteLine($"[{e.Id}] {e.Source} {e.Type}")
        End Select
    End Sub

    Private Sub PrintStatus(what As String, s As StatusDto)
        Console.WriteLine($"{what}: {s.ControlMode}, source={s.Source}, device={If(s.Device.Connected, "connected", "disconnected")}" &
                          $"{If(s.Device.Acquiring, "+acquiring", "")}, level={s.OverallLevel}, baseline={If(s.GoldenRun.Active, "(none)")}")
    End Sub

    Private NotInheritable Class Options
        Public Url As String = "http://localhost:5180/"
        Public Token As String = Environment.GetEnvironmentVariable("OESLM_REMOTE_TOKEN")
        Public Run As Boolean
        Public CaptureName As String
        Public Seconds As Double?
        Public Replace As Boolean
        Public WatchSeconds As Integer = 30

        Public Shared Function Parse(args As String()) As Options
            Dim o As New Options()
            Dim i = 0
            While i < args.Length
                Dim a = args(i)
                Select Case a
                    Case "--url" : i += 1 : o.Url = Value(args, i, a)
                    Case "--token" : i += 1 : o.Token = Value(args, i, a)
                    Case "--run" : o.Run = True
                    Case "--capture" : i += 1 : o.CaptureName = Value(args, i, a)
                    Case "--seconds" : i += 1 : o.Seconds = Double.Parse(Value(args, i, a), Globalization.CultureInfo.InvariantCulture)
                    Case "--replace" : o.Replace = True
                    Case "--watch" : i += 1 : o.WatchSeconds = Integer.Parse(Value(args, i, a), Globalization.CultureInfo.InvariantCulture)
                    Case Else : Throw New ArgumentException($"Unknown option {a}. See the comment at the top of Program.vb.")
                End Select
                i += 1
            End While
            If o.CaptureName IsNot Nothing AndAlso Not o.Run Then Throw New ArgumentException("--capture needs --run.")
            Return o
        End Function

        Private Shared Function Value(args As String(), i As Integer, name As String) As String
            If i >= args.Length Then Throw New ArgumentException($"{name} needs a value.")
            Return args(i)
        End Function
    End Class

End Module
