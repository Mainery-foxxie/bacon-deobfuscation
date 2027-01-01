FROM debian:bookworm-slim AS luau
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl unzip \
    && curl --fail --location --silent --show-error \
       https://github.com/luau-lang/luau/releases/download/0.749/luau-ubuntu.zip -o /tmp/luau.zip \
    && echo 'f568cabf32f3ab69ce164de023cc0a089027092395b03ac66ec7093570f11bc4  /tmp/luau.zip' | sha256sum -c - \
    && unzip /tmp/luau.zip luau luau-ast luau-compile -d /luau \
    && chmod 755 /luau/*

FROM rust:1.100.1-bookworm AS moonveil
RUN curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh \
    && bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet \
    && rm /tmp/dotnet-install.sh
ENV PATH=/usr/share/dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src/moonveil
COPY third_party/moonveil ./
RUN dotnet publish MoonVeil.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o /moonveil-out

FROM rust:1.100.1-bookworm AS moonveil2x
RUN apt-get update \
    && apt-get install -y --no-install-recommends git \
    && rm -rf /var/lib/apt/lists/* \
    && git clone https://github.com/prostone4/Moonveil-2.x-Deobfuscator /build \
    && git -C /build checkout 0ee79dfe6c655177fcffa5271ac9d97589a5e00c \
    && sed -i 's/1024 \* 1024 \* 1024/256 * 1024 * 1024/' /build/src/main.rs \
    && grep -q 'stack_size(256 \* 1024 \* 1024)' /build/src/main.rs
WORKDIR /build
RUN cargo build --release --locked -j 1 \
    && mkdir -p /moonveil2x-out \
    && cp target/release/moonveil /moonveil2x-out/moonveil \
    && chmod 755 /moonveil2x-out/moonveil

FROM rust:1.100.1-bookworm AS build
RUN apt-get update \
    && apt-get install -y --no-install-recommends libssl-dev pkg-config \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY Cargo.toml Cargo.lock ./
COPY src ./src
RUN cargo build --locked --release -j 1 --bin bgdeobf \
    && strip target/release/bgdeobf

FROM debian:trixie-slim
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl libstdc++6 libssl3t64 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /src/target/release/bgdeobf /app/bgdeobf
COPY --from=luau /luau/ /app/lua_bin/
COPY --from=moonveil /moonveil-out/ /app/moonveil/
COPY --from=moonveil2x /moonveil2x-out/ /app/moonveil2x/
RUN mkdir -p /app/moonveil/work && chown 10001:10001 /app/moonveil/work
COPY --chown=10001:10001 test/samples/safe_vm.lua /tmp/bgdeobf-safe.lua
COPY --chown=10001:10001 test/samples/moonveil_sample.luau /tmp/moonveil-sample.luau
ENV BGDEOBF_LUAU_DIR=/app/lua_bin \
    BGDEOBF_MOONVEIL_BIN=/app/moonveil/MoonVeil \
    BGDEOBF_MOONVEIL_2X_BIN=/app/moonveil2x/moonveil \
    PATH=/app/lua_bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin \
    PREFIX=! \
    PREFIX_COMMANDS=true \
    ALLOWED_CHANNELS=1571523290353377382 \
    GUILD_ID=1525943679133552811 \
    WORKERS=1 \
    MAX_QUEUE=2
USER 10001:10001
# Keep the build smoke check on the same isolated-worker path as production.
RUN set -eu; \
    /app/bgdeobf --check; \
    mkdir /tmp/bgdeobf-smoke; \
    export TMPDIR=/tmp/bgdeobf-smoke; \
    /app/bgdeobf /tmp/bgdeobf-safe.lua --no-clean -o /tmp/bgdeobf-recovered.lua; \
    test "$(/app/lua_bin/luau /tmp/bgdeobf-recovered.lua)" = "$(printf 'safe fixture\t41')"; \
    /app/bgdeobf /tmp/bgdeobf-safe.lua -o /tmp/bgdeobf-cleaned.lua; \
    test "$(/app/lua_bin/luau /tmp/bgdeobf-cleaned.lua)" = "$(printf 'safe fixture\t41')"; \
    rm /tmp/bgdeobf-cleaned.lua; \
    /app/moonveil/MoonVeil /tmp/moonveil-sample.luau -o /tmp/moonveil-out.lua; \
    test -s /tmp/moonveil-out.lua; \
    /app/moonveil2x/moonveil 2>/dev/null || test $? -eq 2; \
    rm /tmp/moonveil-sample.luau /tmp/moonveil-out.lua; \
    printf 'local x = = 1' > /tmp/bgdeobf-invalid.lua; \
    if /app/bgdeobf /tmp/bgdeobf-invalid.lua --no-clean -o /tmp/bgdeobf-invalid-result.lua; then exit 1; else test "$?" -eq 2; fi; \
    test ! -e /tmp/bgdeobf-invalid-result.lua; \
    test -z "$(ls -A "$TMPDIR")"; \
    rm /tmp/bgdeobf-safe.lua /tmp/bgdeobf-recovered.lua /tmp/bgdeobf-invalid.lua; \
    rmdir "$TMPDIR"
CMD ["/app/bgdeobf", "--bot"]
