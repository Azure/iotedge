FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine

ARG num_procs=4
ARG TARGETPLATFORM

# Build RocksDB for alpine
RUN apk update && \
    apk add build-base bash perl linux-headers coreutils git snappy-dev

# Keep RocksDB 5 compatible with newer GCC headers and warnings.
RUN git clone -b v5.17.2 --depth 1 https://github.com/facebook/rocksdb.git && \
    cd rocksdb && \
    CFLAGS='-static-libstdc++ -Wno-psabi -Wno-error=deprecated-copy -Wno-error=pessimizing-move -Wno-error=redundant-move -Wno-error=range-loop-construct -DSNAPPY' \
        EXTRA_CXXFLAGS='-include cstdint' \
        PORTABLE=1 \
        make -j ${num_procs} shared_lib && \
    strip librocksdb.so && \
    mkdir -p ../publish/$TARGETPLATFORM && \
    cp -vL ./librocksdb.so ../publish/$TARGETPLATFORM/
