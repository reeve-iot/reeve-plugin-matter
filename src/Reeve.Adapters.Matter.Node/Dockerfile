# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

ARG NODE_IMAGE=node:26-slim@sha256:d1bc497dd8ceb2b022365a924f667bca16d1cfe64079911ede70f426a8346818

FROM ${NODE_IMAGE} AS builder
WORKDIR /build

RUN apt-get update \
 && apt-get install -y --no-install-recommends g++ make python3 \
 && rm -rf /var/lib/apt/lists/*

COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund

COPY tsconfig.json rolldown.config.ts ./
COPY scripts ./scripts
COPY src ./src
RUN npm run bundle
RUN mkdir -p /runtime \
 && cp bundle/main.mjs /runtime/main.mjs \
 && cp bundle/node-flags.mjs /runtime/node-flags.mjs \
 && npm query '#ssh2, #ssh2 *' \
  | node -p "JSON.parse(require('fs').readFileSync(0, 'utf8')).map(n => n.location).join('\\n')" \
  | xargs cp -a --parents -t /runtime
RUN node scripts/third-party-notices.ts matter-adapter /runtime/THIRD-PARTY-NOTICES.md \
      --bundle bundle/packages.json --node-modules /runtime/node_modules

FROM ${NODE_IMAGE} AS epskc-builder
WORKDIR /native
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates cmake g++ git ninja-build python3 \
 && rm -rf /var/lib/apt/lists/*
COPY native/reeve-epskc ./reeve-epskc
RUN cmake -S reeve-epskc -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_POLICY_VERSION_MINIMUM=3.5 \
      -DCMAKE_MAKE_PROGRAM=ninja \
 && cmake --build build --parallel 2 \
 && ctest --test-dir build --output-on-failure \
 && strip build/reeve-epskc \
 && mkdir -p /out \
 && cp build/reeve-epskc /out/reeve-epskc

FROM ${NODE_IMAGE} AS runtime-common
RUN --mount=type=bind,from=repo,source=tools/third-party-notices/os-packages.sh,target=/tmp/os-packages.sh \
    apt-get update \
 && apt-get install -y --no-install-recommends tini \
 && sh /tmp/os-packages.sh /usr/share/doc/reeve/OS-PACKAGES.md \
 && rm -rf /var/lib/apt/lists/*

ARG APP_VERSION=0.0.0
ENV REEVE_APP_VERSION=${APP_VERSION}
ENV NODE_ENV=production

WORKDIR /app
COPY --from=builder /runtime/ ./
COPY --chmod=0755 entrypoint.sh ./entrypoint.sh
RUN printf '\n## Operating system packages\n\n%s %s %s\n' \
      'The operating system packages of this image, with their licences' \
      'and the written offer for their source code,' \
      'are listed in `/usr/share/doc/reeve/OS-PACKAGES.md`.' \
      >> /app/THIRD-PARTY-NOTICES.md
RUN node main.mjs; result=$?; test "$result" -eq 78 && echo "bundle refuses an empty config"
RUN NODE_OPTIONS=--require=/nonexistent MATTER_LEGACY_NODE_OPTIONS=--require=/nonexistent ./entrypoint.sh; \
    result=$?; test "$result" -eq 78 && echo "the entrypoint passes no Node options from the environment"
RUN test "$(MATTER_MAX_OLD_SPACE_MB=256 node node-flags.mjs)" = "--max-old-space-size=256" \
 && test "$(MATTER_LEGACY_NODE_OPTIONS=--require=/nonexistent node node-flags.mjs 2>/dev/null)" = "--max-old-space-size-percentage=33" \
 && echo "the bundled launcher builds the heap flag from maxOldSpaceMb alone"
RUN out="$(MATTER_MAX_OLD_SPACE_MB=64 ./entrypoint.sh 2>&1)"; result=$?; test "$result" -eq 78 \
 && printf '%s\n' "$out" | grep -q 'maxOldSpaceMb' && echo "the entrypoint refuses an old space below the minimum"
RUN node --input-type=module \
      -e "import { createRequire } from 'node:module'; \
          const ssh2 = createRequire('file:///app/main.mjs')('ssh2'); \
          ssh2.utils.parseKey; new ssh2.Client().end()" \
 && echo "ssh2 resolves beside the bundle"

RUN mkdir -p /var/lib/reeve-matter-ota \
 && chown 1000:1000 /var/lib/reeve-matter-ota
USER 1000:1000

FROM runtime-common AS runtime

LABEL org.opencontainers.image.title="Reeve Matter adapter" \
      org.opencontainers.image.description="The Matter controller adapter of the Reeve Matter plugin." \
      org.opencontainers.image.source="https://github.com/reeve-iot/reeve-plugin-matter" \
      org.opencontainers.image.licenses="MIT"

COPY --from=repo LICENSE /usr/share/licenses/reeve/LICENSE

USER root
RUN --mount=type=bind,from=epskc-builder,source=/out,target=/tmp/epskc \
    install -m 0755 /tmp/epskc/reeve-epskc /usr/local/bin/reeve-epskc \
 && /usr/local/bin/reeve-epskc </dev/null; result=$?; test "$result" -eq 2
COPY native/reeve-epskc/THIRD-PARTY-NOTICES.md /usr/share/doc/reeve-epskc/THIRD-PARTY-NOTICES.md
USER 1000:1000

ENTRYPOINT ["/usr/bin/tini", "--", "/app/entrypoint.sh"]
