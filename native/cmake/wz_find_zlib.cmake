# netcdf-c 구성 시 project() 직후에 주입된다(CMAKE_PROJECT_INCLUDE).
# HDF5가 내보낸 정적 타깃이 ZLIB::ZLIB을 참조하므로, netcdf-c의 심볼 검사(try_compile)보다 먼저
# TensorStore zlib(ZLIB_INCLUDE_DIR/ZLIB_LIBRARY로 전달)을 ZLIB::ZLIB으로 정의해 둔다.
find_package(ZLIB REQUIRED)
