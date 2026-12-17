# Build context: repository root
#   docker build -f tools/lichess-bot/Dockerfile --build-arg ENGINE=zanak -t zanak-lichess-bot .
#   docker build -f tools/lichess-bot/Dockerfile --build-arg ENGINE=anak  -t anak-lichess-bot .

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG ENGINE=zanak
ARG ILC_INSTRUCTION_SET=x86-64-v4
WORKDIR /src

# NativeAOT linker prerequisites
RUN apt-get update && apt-get install -y --no-install-recommends \
    clang \
    zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*

# Copy build props and project files first for layer caching
COPY Directory.Build.props ./
COPY src/Anak.Core/Anak.Core.csproj src/Anak.Core/
COPY src/Anak.Data/Anak.Data.csproj src/Anak.Data/
COPY src/Anak.Protocol/Anak.Protocol.csproj src/Anak.Protocol/
COPY src/Anak.Search/Anak.Search.csproj src/Anak.Search/
COPY src/Zanak/Zanak.csproj src/Zanak/

RUN if [ "$ENGINE" = "anak" ]; then \
      dotnet restore src/Anak.Protocol/Anak.Protocol.csproj -r linux-x64 -p:PublishAot=true; \
    else \
      dotnet restore src/Zanak/Zanak.csproj -r linux-x64 -p:PublishAot=true; \
    fi

# Copy source and required engine assets
COPY src/Anak.Core/ src/Anak.Core/
COPY src/Anak.Data/ src/Anak.Data/
COPY src/Anak.Protocol/ src/Anak.Protocol/
COPY src/Anak.Search/ src/Anak.Search/
COPY src/Zanak/ src/Zanak/
COPY networks/ networks/

RUN if [ "$ENGINE" = "anak" ]; then \
      dotnet publish src/Anak.Protocol/Anak.Protocol.csproj -c Release -r linux-x64 --no-restore -p:PublishAot=true -p:IlcInstructionSet=${ILC_INSTRUCTION_SET} -o /out/engine; \
    else \
      dotnet publish src/Zanak/Zanak.csproj -c Release -r linux-x64 --no-restore -p:PublishAot=true -p:IlcInstructionSet=${ILC_INSTRUCTION_SET} -o /out/engine; \
    fi

FROM python:3.12-slim AS lichess-bot-src
RUN apt-get update && apt-get install -y --no-install-recommends \
    git \
    ca-certificates \
    && rm -rf /var/lib/apt/lists/* \
    && git clone --depth 1 https://github.com/lichess-bot-devs/lichess-bot.git /lichess-bot \
    && rm -rf /lichess-bot/.git \
    && python3 -c "import urllib.request; urllib.request.urlretrieve('https://raw.githubusercontent.com/michaeldv/donna_opening_books/master/rodent.bin', '/rodent.bin')"

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0 AS runtime
ARG ENGINE=zanak
WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates \
    python3 \
    python3-pip \
    python3-venv \
    && rm -rf /var/lib/apt/lists/* \
    && python3 -m venv /app/.venv

ENV PATH="/app/.venv/bin:$PATH" \
    PYTHONUNBUFFERED=1

# Install lichess-bot without shipping git or .git metadata in runtime
COPY --from=lichess-bot-src /lichess-bot /app/lichess-bot
RUN pip install --no-cache-dir -r /app/lichess-bot/requirements.txt

# Copy published engine (includes networks/*.nnue), books, and Syzygy tablebases
COPY --from=build /out/engine /app/engine
COPY book.bin /app/engine/book.bin
COPY --from=lichess-bot-src /rodent.bin /app/engine/rodent.bin
COPY syzygy/ /app/engine/syzygy/

# Copy bot configuration template and entrypoint
COPY tools/lichess-bot/config.yml.template /app/config.zanak.yml.template
COPY tools/lichess-bot/config.anak.yml.template /app/config.anak.yml.template
RUN cp "/app/config.${ENGINE}.yml.template" /app/config.yml.template
COPY tools/lichess-bot/entrypoint.sh /app/entrypoint.sh
RUN sed -i 's/\r$//' /app/entrypoint.sh && chmod +x /app/entrypoint.sh

ENTRYPOINT ["/app/entrypoint.sh"]
