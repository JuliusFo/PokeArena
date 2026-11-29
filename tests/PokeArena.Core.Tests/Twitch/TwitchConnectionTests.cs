using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PokeArena.Core.Chat;
using PokeArena.Core.Tests.Fakes;
using PokeArena.Core.Twitch;
using PokeArena.Core.Twitch.Auth;
using PokeArena.Core.Twitch.EventSub;
using PokeArena.Core.Twitch.Helix;

namespace PokeArena.Core.Tests.Twitch;

/// <summary>Login, connect, chat in and out — against fake HTTP and fake sockets.</summary>
public class TwitchConnectionTests
{
    private const string Id = "https://id.twitch.tv/oauth2/";
    private const string Helix = "https://api.twitch.tv/helix/";

    private readonly FakeHttpHandler _http = new();
    private readonly FakeEventSubSockets _sockets = new();
    private readonly FakeSecretStore _secrets = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 12, 10, 0, 0, TimeSpan.Zero));
    private readonly TwitchOptions _options = new() { ClientId = "client-1", Channel = "#ShiyoFurball" };
    private readonly ChatInbox _inbox = new();
    private readonly ChatLog _chatLog;
    private readonly StreamStatus _stream = new();
    private readonly TwitchTokenProvider _tokens;
    private readonly HelixClient _helix;
    private readonly TwitchConnection _connection;

    public TwitchConnectionTests()
    {
        var http = new HttpClient(_http);
        var auth = new TwitchAuthClient(http, _options, _time);
        _chatLog = new ChatLog(_time);
        _tokens = new TwitchTokenProvider(auth, _secrets, _time, NullLogger<TwitchTokenProvider>.Instance);
        _helix = new HelixClient(http, _options, _tokens);
        _connection = new TwitchConnection(
            _options,
            auth,
            _tokens,
            _helix,
            new EventSubSession(_sockets, _time, NullLogger<EventSubSession>.Instance),
            _inbox,
            _chatLog,
            _stream,
            _time,
            NullLogger<TwitchConnection>.Instance);
    }

    [Fact]
    public void Start_without_channel_reports_not_configured()
    {
        _options.Channel = "";

        _connection.Start();

        Assert.Equal(TwitchStatus.NotConfigured, _connection.State.Status);
    }

    [Fact]
    public void Start_without_login_waits_for_sign_in()
    {
        _connection.Start();

        Assert.Equal(TwitchStatus.SignedOut, _connection.State.Status);
    }

    [Fact]
    public async Task Device_login_then_connect_and_receive_chat()
    {
        _http.On(HttpMethod.Post, Id + "device", HttpStatusCode.OK, """
                {"device_code":"dev-1","expires_in":1800,"interval":5,"user_code":"ABCDEFGH","verification_uri":"https://www.twitch.tv/activate"}
                """)
            .On(HttpMethod.Post, Id + "token", HttpStatusCode.BadRequest, """{"status":400,"message":"authorization_pending"}""")
            .On(HttpMethod.Post, Id + "token", HttpStatusCode.OK, """{"access_token":"at-1","expires_in":14400,"refresh_token":"rt-1"}""");
        ArrangeConnect();

        await _connection.BeginLoginAsync();
        Assert.Equal(TwitchStatus.WaitingForLogin, _connection.State.Status);
        Assert.Equal("ABCDEFGH", _connection.State.Login?.UserCode);

        await AdvanceUntilAsync(() => _http.RequestsTo(Id + "token").Count() == 2, TimeSpan.FromSeconds(5));
        var socket = await _sockets.NextAsync();
        socket.Push(EventSubFrames.Welcome("session-7"));

        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);
        Assert.Equal("pokearenabot", _connection.State.BotLogin);
        Assert.Equal(new ChatTarget("42", "shiyofurball", "2001", "pokearenabot"), _connection.Target);
        var subscribe = _http.RequestsTo(Helix + "eventsub/subscriptions").First();
        Assert.Contains("\"type\":\"channel.chat.message\"", subscribe.Body);
        Assert.Contains("\"session_id\":\"session-7\"", subscribe.Body);
        Assert.Contains("\"broadcaster_user_id\":\"42\"", subscribe.Body);
        Assert.Equal("Bearer at-1", subscribe.Authorization);
        Assert.Equal("client-1", subscribe.ClientId);
        Assert.Contains("login=shiyofurball", _http.RequestsTo(Helix + "users").Single().Url);

        socket.Push(EventSubFrames.ChatMessage("!pokearena"));
        var message = await ReadInboxAsync();
        Assert.Equal("!pokearena", message.Text);

        await _connection.DisconnectAsync();
        Assert.Equal(TwitchStatus.Disconnected, _connection.State.Status);
        Assert.Null(_connection.Target);
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task A_busy_twitch_or_a_timeout_while_polling_the_login_is_tried_again()
    {
        _http.On(HttpMethod.Post, Id + "device", HttpStatusCode.OK, """
                {"device_code":"dev-1","expires_in":1800,"interval":5,"user_code":"ABCDEFGH","verification_uri":"https://www.twitch.tv/activate"}
                """)
            .On(HttpMethod.Post, Id + "token", HttpStatusCode.ServiceUnavailable, """{"status":503,"message":"busy"}""")
            .On(HttpMethod.Post, Id + "token", () => throw new TaskCanceledException("timeout", new TimeoutException()))
            .On(HttpMethod.Post, Id + "token", HttpStatusCode.OK, """{"access_token":"at-1","expires_in":14400,"refresh_token":"rt-1"}""");
        ArrangeConnect();

        await _connection.BeginLoginAsync();
        await AdvanceUntilAsync(() => _http.RequestsTo(Id + "token").Count() == 3, TimeSpan.FromSeconds(5));
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome());

        // Before review 1.8.1 (A4) the 503 or the timeout ended the login with „LoginFailed“.
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);
        await _connection.DisconnectAsync();
    }

    [Theory]
    [InlineData("http", false, true)]
    [InlineData("503", false, true)]
    [InlineData("429", false, true)]
    [InlineData("400", false, false)]
    [InlineData("timeout", false, true)]
    [InlineData("timeout", true, false)]
    [InlineData("other", false, false)]
    public void Only_hiccups_count_as_transient(string kind, bool cancelled, bool transient)
    {
        Exception ex = kind switch
        {
            "http" => new HttpRequestException("no network"),
            "503" => new TwitchApiException(HttpStatusCode.ServiceUnavailable, "busy"),
            "429" => new TwitchApiException(HttpStatusCode.TooManyRequests, "slow down"),
            "400" => new TwitchApiException(HttpStatusCode.BadRequest, "bad"),
            "timeout" => new TaskCanceledException("timeout", new TimeoutException()),
            _ => new InvalidOperationException(),
        };

        Assert.Equal(transient, TwitchConnection.IsTransient(ex, new CancellationToken(cancelled)));
    }

    [Fact]
    public async Task Lost_connection_is_retried_with_a_new_session()
    {
        StoreLogin();
        ArrangeConnect();

        _connection.Start();
        var first = await _sockets.NextAsync();
        first.Push(EventSubFrames.Welcome("session-1"));
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);

        first.ServerClose("4006 network error");
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Reconnecting);
        Assert.Equal(TwitchProblem.ConnectionLost, _connection.State.Problem);
        Assert.Null(_connection.Target);

        await AdvanceUntilAsync(() => _sockets.ConnectedUrls.Count == 2, TwitchConnection.RetryDelay(1));
        var second = await _sockets.NextAsync();
        second.Push(EventSubFrames.Welcome("session-2"));

        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);
        Assert.Equal(6, _http.RequestsTo(Helix + "eventsub/subscriptions").Count());
        await _connection.DisconnectAsync();
    }

    [Fact]
    public async Task Rejected_login_signs_out_and_asks_for_a_new_login()
    {
        StoreLogin();
        _http.On(HttpMethod.Get, Id + "validate", HttpStatusCode.Unauthorized, """{"status":401,"message":"invalid access token"}""")
            .On(HttpMethod.Post, Id + "token", HttpStatusCode.BadRequest, """{"status":400,"message":"Invalid refresh token"}""");

        _connection.Start();

        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.SignedOut);
        Assert.Equal(TwitchProblem.SessionExpired, _connection.State.Problem);
        Assert.False(_tokens.HasToken);
    }

    [Fact]
    public async Task Unknown_channel_stops_without_retrying()
    {
        StoreLogin();
        _http.On(HttpMethod.Get, Id + "validate", HttpStatusCode.OK, ValidJson)
            .On(HttpMethod.Get, Helix + "users", HttpStatusCode.OK, """{"data":[]}""");

        _connection.Start();

        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Failed);
        Assert.Equal(TwitchProblem.ChannelNotFound, _connection.State.Problem);
    }

    [Fact]
    public async Task Sender_posts_through_helix_when_connected_and_only_logs_in_the_dry_run()
    {
        StoreLogin();
        ArrangeConnect();
        _http.On(HttpMethod.Post, Helix + "chat/messages", HttpStatusCode.OK, """{"data":[{"message_id":"x","is_sent":true,"drop_reason":null}]}""");
        var dryRun = new DryRunMode();
        var sender = new ChatSender(_helix, _connection, dryRun, _chatLog, _time, NullLogger<ChatSender>.Instance);
        await sender.StartAsync(TestContext.Current.CancellationToken);
        _connection.Start();
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome());
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);

        sender.Send("Hallo Chat");
        await Eventually.TrueAsync(() => _http.RequestsTo(Helix + "chat/messages").Any());
        dryRun.Enabled = true;
        sender.Send("Nur im Log");

        var sent = _http.RequestsTo(Helix + "chat/messages").Single();
        Assert.Contains("\"broadcaster_id\":\"42\"", sent.Body);
        Assert.Contains("\"sender_id\":\"2001\"", sent.Body);
        Assert.Contains("\"message\":\"Hallo Chat\"", sent.Body);
        await Eventually.TrueAsync(() => _chatLog.Snapshot().Any(e => e.Kind == ChatLogKind.Outgoing && !e.DryRun));
        Assert.Contains(_chatLog.Snapshot(), e => e is { Kind: ChatLogKind.Outgoing, DryRun: true, Text: "Nur im Log" });

        await sender.StopAsync(TestContext.Current.CancellationToken);
        await _connection.DisconnectAsync();
    }

    [Fact]
    public async Task Connect_reads_the_live_state_and_follows_stream_events()
    {
        StoreLogin();
        _http.On(HttpMethod.Get, Helix + "streams", HttpStatusCode.OK, """{"data":[{"id":"s-1","user_id":"42","type":"live"}]}""");
        ArrangeConnect();

        _connection.Start();
        var socket = await _sockets.NextAsync();
        socket.Push(EventSubFrames.Welcome());

        await Eventually.TrueAsync(() => _stream.IsLive);
        var subscriptions = _http.RequestsTo(Helix + "eventsub/subscriptions").Select(r => r.Body).ToList();
        Assert.Contains(subscriptions, b => b.Contains("\"type\":\"stream.online\"") && b.Contains("\"broadcaster_user_id\":\"42\""));
        Assert.Contains(subscriptions, b => b.Contains("\"type\":\"stream.offline\"") && b.Contains("\"broadcaster_user_id\":\"42\""));
        Assert.Contains("user_id=42", _http.RequestsTo(Helix + "streams").Single().Url);

        // Asked only after both subscriptions exist, or a change in between would get lost (Core pitfall).
        var order = _http.Requests.Select(r => r.Url).ToList();
        Assert.True(
            order.FindIndex(u => u.StartsWith(Helix + "streams", StringComparison.Ordinal))
                > order.FindLastIndex(u => u.StartsWith(Helix + "eventsub/subscriptions", StringComparison.Ordinal)));
        Assert.Contains(_chatLog.Snapshot(), e => e.Text == "Der Stream ist live – PokeArena nimmt Befehle an.");

        socket.Push(EventSubFrames.Stream("stream.offline"));
        await Eventually.TrueAsync(() => !_stream.IsLive);
        socket.Push(EventSubFrames.Stream("stream.online"));
        await Eventually.TrueAsync(() => _stream.IsLive);

        await _connection.DisconnectAsync();
    }

    [Fact]
    public async Task Hourly_check_catches_a_missed_stream_event()
    {
        StoreLogin();
        ArrangeConnect();
        _http.On(HttpMethod.Get, Helix + "streams", HttpStatusCode.OK, """{"data":[{"id":"s-1","user_id":"42","type":"live"}]}""");

        _connection.Start();
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome(keepaliveSeconds: 7200));
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);
        await Eventually.TrueAsync(() => _chatLog.Snapshot().Any(e => e.Text.StartsWith("Der Stream ist offline", StringComparison.Ordinal)));
        Assert.False(_stream.IsLive);

        _time.Advance(TwitchConnection.ValidationInterval);

        await Eventually.TrueAsync(() => _stream.IsLive);
        await _connection.DisconnectAsync();
    }

    [Fact]
    public async Task A_login_with_the_channel_account_stops_with_a_hint()
    {
        StoreLogin();
        _http.On(HttpMethod.Get, Id + "validate", HttpStatusCode.OK,
                """{"client_id":"client-1","login":"shiyofurball","scopes":["user:read:chat","user:write:chat","user:bot"],"user_id":"42","expires_in":14000}""")
            .On(HttpMethod.Get, Helix + "users", HttpStatusCode.OK, """{"data":[{"id":"42","login":"shiyofurball","display_name":"ShiyoFurball"}]}""");

        _connection.Start();

        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Failed);
        Assert.Equal(TwitchProblem.WrongAccount, _connection.State.Problem);
        Assert.Empty(_sockets.ConnectedUrls);
        Assert.True(_tokens.HasToken);
    }

    [Fact]
    public async Task A_revoked_authorization_signs_the_bot_out()
    {
        StoreLogin();
        ArrangeConnect();
        _connection.Start();
        var socket = await _sockets.NextAsync();
        socket.Push(EventSubFrames.Welcome());
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);

        socket.Push(EventSubFrames.Revocation("authorization_revoked"));

        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.SignedOut);
        Assert.Equal(TwitchProblem.SessionExpired, _connection.State.Problem);
        Assert.False(_tokens.HasToken);
    }

    [Fact]
    public async Task A_refused_subscription_is_retried_and_only_403_stops()
    {
        StoreLogin();
        _http.On(HttpMethod.Post, Helix + "eventsub/subscriptions", HttpStatusCode.BadRequest, """{"status":400,"message":"session does not exist"}""");
        ArrangeConnect();

        _connection.Start();
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome("session-1"));

        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Reconnecting);
        await AdvanceUntilAsync(() => _sockets.ConnectedUrls.Count == 2, TwitchConnection.RetryDelay(1));
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome("session-2"));
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);
        await _connection.DisconnectAsync();
    }

    [Fact]
    public async Task Forbidden_subscription_stops_with_missing_permission()
    {
        StoreLogin();
        _http.On(HttpMethod.Post, Helix + "eventsub/subscriptions", HttpStatusCode.Forbidden, """{"status":403,"message":"forbidden"}""");
        ArrangeConnect();

        _connection.Start();
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome());

        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Failed);
        Assert.Equal(TwitchProblem.MissingPermission, _connection.State.Problem);
    }

    [Fact]
    public async Task A_stream_that_went_live_just_before_the_start_is_found_by_a_recheck()
    {
        StoreLogin();
        ArrangeConnect();
        _http.On(HttpMethod.Get, Helix + "streams", HttpStatusCode.OK, """{"data":[{"id":"s-1","user_id":"42","type":"live"}]}""");

        _connection.Start();
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome(keepaliveSeconds: 7200));
        await Eventually.TrueAsync(() => _http.RequestsTo(Helix + "streams").Count() == 1);
        Assert.False(_stream.IsLive);

        // In steps: the recheck arms its timer only after the session has started, which can be just after the first
        // request is recorded — one big step before that skipped the timer and failed about every third run.
        await AdvanceUntilAsync(() => _stream.IsLive, TimeSpan.FromSeconds(30));

        Assert.Equal(2, _http.RequestsTo(Helix + "streams").Count());
        await _connection.DisconnectAsync();
    }

    [Fact]
    public async Task A_lagging_check_does_not_override_a_recent_stream_event()
    {
        StoreLogin();
        ArrangeConnect();

        _connection.Start();
        var socket = await _sockets.NextAsync();
        socket.Push(EventSubFrames.Welcome(keepaliveSeconds: 7200));
        await Eventually.TrueAsync(() => _http.RequestsTo(Helix + "streams").Count() == 1);
        socket.Push(EventSubFrames.Stream("stream.online"));
        await Eventually.TrueAsync(() => _stream.IsLive);
        socket.Push(EventSubFrames.Stream("stream.offline"));
        await Eventually.TrueAsync(() => !_stream.IsLive);

        // Helix still says live minutes after the offline event: the event wins. Had the first recheck set the
        // channel live, the rechecks would stop and there would be no third request.
        _http.On(HttpMethod.Get, Helix + "streams", HttpStatusCode.OK, """{"data":[{"id":"s-1","user_id":"42","type":"live"}]}""");
        // In steps, like the recheck test above: a timer armed after a big step would never fire.
        await AdvanceUntilAsync(() => _http.RequestsTo(Helix + "streams").Count() == 2, TimeSpan.FromSeconds(30));
        await AdvanceUntilAsync(() => _http.RequestsTo(Helix + "streams").Count() == 3, TimeSpan.FromSeconds(30));

        Assert.False(_stream.IsLive);
        await _connection.DisconnectAsync();
    }

    [Fact]
    public async Task A_message_waits_for_a_reconnect_and_queued_messages_are_sent_before_stopping()
    {
        StoreLogin();
        ArrangeConnect();
        _http.On(HttpMethod.Post, Helix + "chat/messages", HttpStatusCode.OK, """{"data":[{"message_id":"x","is_sent":true,"drop_reason":null}]}""");
        var sender = new ChatSender(_helix, _connection, new DryRunMode(), _chatLog, _time, NullLogger<ChatSender>.Instance);
        await sender.StartAsync(TestContext.Current.CancellationToken);
        _connection.Start();
        var first = await _sockets.NextAsync();
        first.Push(EventSubFrames.Welcome("session-1"));
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);
        first.ServerClose("4006 network error");
        await Eventually.TrueAsync(() => _connection.Target is null);

        sender.Send("Der Boss wurde besiegt!");
        var stopping = sender.StopAsync(TestContext.Current.CancellationToken);
        await AdvanceUntilAsync(() => _sockets.ConnectedUrls.Count == 2, TimeSpan.FromSeconds(1));
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome("session-2"));
        await AdvanceUntilAsync(() => stopping.IsCompleted, TimeSpan.FromSeconds(1));

        Assert.Contains("Der Boss wurde besiegt!", _http.RequestsTo(Helix + "chat/messages").Single().Body);
        await _connection.DisconnectAsync();
    }

    [Fact]
    public async Task Without_twitch_the_queue_waits_one_minute_in_total_not_per_message()
    {
        var sender = new ChatSender(_helix, _connection, new DryRunMode(), _chatLog, _time, NullLogger<ChatSender>.Instance);
        await sender.StartAsync(TestContext.Current.CancellationToken);
        int Dropped() => _chatLog.Snapshot().Count(e => e.Kind == ChatLogKind.Warning && e.Text.StartsWith("Nicht mit Twitch verbunden", StringComparison.Ordinal));

        sender.Send("eins");
        sender.Send("zwei");
        sender.Send("drei");
        await AdvanceUntilAsync(() => Dropped() >= 1, TimeSpan.FromSeconds(2));

        // The other two are not held for another minute each.
        await Eventually.TrueAsync(() => Dropped() == 3);
        await sender.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task After_a_dropped_backlog_the_next_message_waits_again()
    {
        StoreLogin();
        _http.On(HttpMethod.Post, Helix + "chat/messages", HttpStatusCode.OK, """{"data":[{"message_id":"x","is_sent":true,"drop_reason":null}]}""");
        var targets = new SettableTarget();
        var sender = new ChatSender(_helix, targets, new DryRunMode(), _chatLog, _time, NullLogger<ChatSender>.Instance);
        await sender.StartAsync(TestContext.Current.CancellationToken);

        sender.Send("verworfen");
        await AdvanceUntilAsync(() => _chatLog.Snapshot().Any(e => e.Kind == ChatLogKind.Warning), TimeSpan.FromSeconds(2));

        // Later, during another short reconnect, a fight result waits for the connection instead of being dropped.
        _time.Advance(TimeSpan.FromMinutes(5));
        sender.Send("Der Boss wurde besiegt!");
        _time.Advance(TimeSpan.FromSeconds(3));
        targets.Target = new ChatTarget("42", "shiyofurball", "2001", "pokearenabot");
        await AdvanceUntilAsync(() => _http.RequestsTo(Helix + "chat/messages").Any(), TimeSpan.FromSeconds(1));

        Assert.Contains("Der Boss wurde besiegt!", _http.RequestsTo(Helix + "chat/messages").Single().Body);
        await sender.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Stopping_without_twitch_waits_three_seconds_not_a_minute()
    {
        var clock = new TimerCountingTimeProvider();
        var sender = new ChatSender(_helix, new SettableTarget(), new DryRunMode(), _chatLog, clock, NullLogger<ChatSender>.Instance);
        await sender.StartAsync(TestContext.Current.CancellationToken);
        sender.Send("Der Boss wurde besiegt!");
        await Eventually.TrueAsync(() => clock.ActiveTimers > 0);

        // Closed during a Twitch outage: the queued message gets the stop wait, not its full minute (R1 second review,
        // test from review 1.8.1, C9).
        var stopping = sender.StopAsync(TestContext.Current.CancellationToken);
        for (var waited = TimeSpan.Zero; !stopping.IsCompleted && waited < ChatSender.TargetWait; waited += TimeSpan.FromSeconds(1))
        {
            await Eventually.TrueAsync(() => stopping.IsCompleted || clock.ActiveTimers > 0);
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(stopping.IsCompleted);
        Assert.True(clock.GetUtcNow() - clock.Start <= ChatSender.StopTargetWait + TimeSpan.FromSeconds(2));
        Assert.Contains(_chatLog.Snapshot(), e => e.Text.StartsWith("Nicht mit Twitch verbunden", StringComparison.Ordinal));
    }

    private sealed class SettableTarget : IChatTargetSource
    {
        public ChatTarget? Target { get; set; }
    }

    [Fact]
    public async Task The_sender_splits_long_texts_and_keeps_one_second_between_messages()
    {
        StoreLogin();
        _http.On(HttpMethod.Post, Helix + "chat/messages", HttpStatusCode.OK, """{"data":[{"message_id":"x","is_sent":true,"drop_reason":null}]}""");

        // The sender alone on its own clock: its only timer is the limiter's wait (review 1.8.1, C5 – the old test saw
        // a missing limiter only when it lost a race).
        var clock = new TimerCountingTimeProvider();
        clock.SetUtcNow(_time.GetUtcNow());
        var targets = new SettableTarget { Target = new ChatTarget("42", "shiyofurball", "2001", "pokearenabot") };
        var sender = new ChatSender(_helix, targets, new DryRunMode(), _chatLog, clock, NullLogger<ChatSender>.Instance);
        await sender.StartAsync(TestContext.Current.CancellationToken);
        int Posted() => _http.RequestsTo(Helix + "chat/messages").Count();

        sender.Send(string.Join(' ', Enumerable.Repeat("Pikachu", 75)));

        // Without the limiter the second part goes out at once and no timer is ever armed.
        await Eventually.TrueAsync(() => Posted() >= 2 || (Posted() == 1 && clock.ActiveTimers > 0));
        Assert.Equal(1, Posted());

        clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Equal(1, Posted());
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Eventually.TrueAsync(() => Posted() == 2);
        Assert.All(_http.RequestsTo(Helix + "chat/messages"), r => Assert.True(r.Body.Length < ChatText.MaxLength + 200));

        await sender.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Hints_go_out_once_per_viewer_command_and_interval_except_in_the_dry_run()
    {
        StoreLogin();
        ArrangeConnect();
        _http.On(HttpMethod.Post, Helix + "chat/messages", HttpStatusCode.OK, """{"data":[{"message_id":"x","is_sent":true,"drop_reason":null}]}""");
        var dryRun = new DryRunMode();
        var sender = new ChatSender(_helix, _connection, dryRun, _chatLog, _time, NullLogger<ChatSender>.Instance);
        await sender.StartAsync(TestContext.Current.CancellationToken);
        _connection.Start();
        (await _sockets.NextAsync()).Push(EventSubFrames.Welcome(keepaliveSeconds: 7200));
        await Eventually.TrueAsync(() => _connection.State.Status == TwitchStatus.Connected);

        sender.SendHint("1", "fight", "erster");
        sender.SendHint("1", "fight", "gedrosselt");
        sender.SendHint("1", "registrieren", "anderer Befehl");
        sender.SendHint("2", "fight", "anderer Zuschauer");
        _time.Advance(ChatSender.HintInterval);
        sender.SendHint("1", "fight", "wieder erlaubt");
        await AdvanceUntilAsync(() => _http.RequestsTo(Helix + "chat/messages").Count() == 4, TimeSpan.FromSeconds(1));

        var posted = _http.RequestsTo(Helix + "chat/messages").Select(r => r.Body).ToList();
        Assert.All(["erster", "anderer Befehl", "anderer Zuschauer", "wieder erlaubt"], text => Assert.Contains(posted, b => b.Contains(text, StringComparison.Ordinal)));
        Assert.DoesNotContain(posted, b => b.Contains("gedrosselt", StringComparison.Ordinal));

        // The streamer tests replies on purpose: the dry run is never throttled.
        dryRun.Enabled = true;
        sender.SendHint("probelauf:a", "fight", "Probe 1");
        sender.SendHint("probelauf:a", "fight", "Probe 2");
        Assert.Equal(2, _chatLog.Snapshot().Count(e => e is { Kind: ChatLogKind.Outgoing, DryRun: true }));

        await sender.StopAsync(TestContext.Current.CancellationToken);
        await _connection.DisconnectAsync();
    }

    private const string ValidJson =
        """{"client_id":"client-1","login":"pokearenabot","scopes":["user:read:chat","user:write:chat","user:bot"],"user_id":"2001","expires_in":14000}""";

    private void StoreLogin() => _tokens.Save(new TwitchToken("at-1", "rt-1", _time.GetUtcNow().AddHours(4)));

    private void ArrangeConnect() =>
        _http.On(HttpMethod.Get, Id + "validate", HttpStatusCode.OK, ValidJson)
            .On(HttpMethod.Get, Helix + "users", HttpStatusCode.OK, """{"data":[{"id":"42","login":"shiyofurball","display_name":"ShiyoFurball"}]}""")
            .On(HttpMethod.Post, Helix + "eventsub/subscriptions", HttpStatusCode.Accepted, """{"data":[{"id":"sub-1","status":"enabled"}]}""")
            .On(HttpMethod.Get, Helix + "streams", HttpStatusCode.OK, """{"data":[]}""");

    private async Task<ChatMessage> ReadInboxAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return Assert.IsType<ChatMessage>(await _inbox.Reader.ReadAsync(timeout.Token));
    }

    /// <summary>Advances fake time in steps until <paramref name="condition"/> holds (for polling loops).</summary>
    private async Task AdvanceUntilAsync(Func<bool> condition, TimeSpan step)
    {
        for (var i = 0; i < 50 && !condition(); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            _time.Advance(step);
        }

        await Eventually.TrueAsync(condition);
    }
}
