# netCDF 읽기용 netcdf-c + HDF5 정적 빌드 (ADDITIONAL_SPEC A-28).
#
# 두 라이브러리를 ExternalProject로 정적 빌드해 weather_vis_zarr에 링크한다.
# libnetcdf가 설치되지 않은 환경(특히 Windows)에서도 추가 설치 없이 동작하게 하기 위함이다.
# zlib은 TensorStore가 이미 빌드한 것(ZLIB_zlib_impl, Chromium zlib)을 같이 쓴다.
# 같은 공유 라이브러리 안에 zlib 사본이 둘 생기지 않게 하기 위해서다.
#
# 입력: TensorStore 하위 디렉터리가 먼저 add_subdirectory 되어 있어야 한다(ZLIB_zlib_impl 타깃).
# 출력: INTERFACE 타깃 wz_netcdf_static (헤더 경로 + 정적 라이브러리 링크 순서).

include(ExternalProject)

set(WZ_HDF5_VERSION 1.14.6)
set(WZ_NETCDF_VERSION 4.9.3)
# URL은 캐시 변수다. 오프라인 빌드 시 미리 받은 압축 파일 경로로 바꿀 수 있다(SHA256은 그대로 검사).
set(WZ_HDF5_URL "https://github.com/HDFGroup/hdf5/releases/download/hdf5_${WZ_HDF5_VERSION}/hdf5-${WZ_HDF5_VERSION}.tar.gz"
  CACHE STRING "HDF5 source archive (URL or local path)")
set(WZ_HDF5_SHA256 e4defbac30f50d64e1556374aa49e574417c9e72c6b1de7a4ff88c4b1bea6e9b)
set(WZ_NETCDF_URL "https://github.com/Unidata/netcdf-c/archive/refs/tags/v${WZ_NETCDF_VERSION}.tar.gz"
  CACHE STRING "netcdf-c source archive (URL or local path)")
set(WZ_NETCDF_SHA256 990f46d49525d6ab5dc4249f8684c6deeaf54de6fec63a187e9fb382cc0ffdff)

if(NOT TARGET ZLIB_zlib_impl)
  message(FATAL_ERROR "netcdf_static.cmake: TensorStore zlib target ZLIB_zlib_impl not found")
endif()

set(WZ_NC_PREFIX "${CMAKE_CURRENT_BINARY_DIR}/netcdf-static")
set(WZ_ZLIB_INCLUDE "${FETCHCONTENT_BASE_DIR}/zlib-src")
set(WZ_ZLIB_LIBRARY "$<TARGET_FILE:ZLIB_zlib_impl>")

# Chromium zlib: zconf.h가 chromeconf.h로 심볼 이름을 바꾸지 않도록 TensorStore와 같은 정의를 쓴다.
set(WZ_DEP_C_FLAGS "${CMAKE_C_FLAGS} -DCHROMIUM_ZLIB_NO_CHROMECONF")
if(MSVC)
  set(WZ_DEP_C_FLAGS "${CMAKE_C_FLAGS} /DCHROMIUM_ZLIB_NO_CHROMECONF")
endif()

if(WIN32)
  set(WZ_HDF5_LIB "${WZ_NC_PREFIX}/lib/libhdf5${CMAKE_STATIC_LIBRARY_SUFFIX}")
  set(WZ_HDF5_HL_LIB "${WZ_NC_PREFIX}/lib/libhdf5_hl${CMAKE_STATIC_LIBRARY_SUFFIX}")
  set(WZ_NETCDF_LIB "${WZ_NC_PREFIX}/lib/netcdf${CMAKE_STATIC_LIBRARY_SUFFIX}")
else()
  set(WZ_HDF5_LIB "${WZ_NC_PREFIX}/lib/libhdf5.a")
  set(WZ_HDF5_HL_LIB "${WZ_NC_PREFIX}/lib/libhdf5_hl.a")
  set(WZ_NETCDF_LIB "${WZ_NC_PREFIX}/lib/libnetcdf.a")
endif()

set(WZ_DEP_COMMON_ARGS
  -DCMAKE_BUILD_TYPE=Release
  -DCMAKE_INSTALL_PREFIX=${WZ_NC_PREFIX}
  -DCMAKE_INSTALL_LIBDIR=lib
  -DCMAKE_PREFIX_PATH=${WZ_NC_PREFIX}
  -DCMAKE_C_COMPILER=${CMAKE_C_COMPILER}
  -DCMAKE_CXX_COMPILER=${CMAKE_CXX_COMPILER}
  -DCMAKE_C_FLAGS=${WZ_DEP_C_FLAGS}
  -DCMAKE_POSITION_INDEPENDENT_CODE=ON
  -DCMAKE_MSVC_RUNTIME_LIBRARY=${CMAKE_MSVC_RUNTIME_LIBRARY}
  -DCMAKE_OSX_ARCHITECTURES=${CMAKE_OSX_ARCHITECTURES}
  -DCMAKE_OSX_DEPLOYMENT_TARGET=${CMAKE_OSX_DEPLOYMENT_TARGET}
  -DBUILD_SHARED_LIBS=OFF
  -DBUILD_TESTING=OFF
  -DZLIB_INCLUDE_DIR=${WZ_ZLIB_INCLUDE}
  -DZLIB_LIBRARY=${WZ_ZLIB_LIBRARY}
  -DZLIB_LIBRARY_RELEASE=${WZ_ZLIB_LIBRARY}
  -DZLIB_USE_STATIC_LIBS=ON)

ExternalProject_Add(wz_hdf5
  URL "${WZ_HDF5_URL}"
  URL_HASH SHA256=${WZ_HDF5_SHA256}
  DOWNLOAD_EXTRACT_TIMESTAMP ON
  DEPENDS ZLIB_zlib_impl
  CMAKE_GENERATOR "${CMAKE_GENERATOR}"
  CMAKE_ARGS ${WZ_DEP_COMMON_ARGS}
    -DBUILD_STATIC_LIBS=ON
    -DHDF5_BUILD_TOOLS=OFF
    -DHDF5_BUILD_UTILS=OFF
    -DHDF5_BUILD_EXAMPLES=OFF
    -DHDF5_BUILD_CPP_LIB=OFF
    -DHDF5_BUILD_FORTRAN=OFF
    -DHDF5_BUILD_JAVA=OFF
    -DHDF5_BUILD_HL_LIB=ON
    -DHDF5_BUILD_DOC=OFF
    -DHDF5_ENABLE_Z_LIB_SUPPORT=ON
    -DHDF5_MODULE_MODE_ZLIB=ON
    -DZLIB_USE_EXTERNAL=OFF
    -DHDF5_ENABLE_SZIP_SUPPORT=OFF
    -DHDF5_ENABLE_THREADSAFE=OFF
    -DHDF5_ENABLE_PARALLEL=OFF
    -DHDF5_ALLOW_EXTERNAL_SUPPORT=NO
  BUILD_BYPRODUCTS "${WZ_HDF5_LIB}" "${WZ_HDF5_HL_LIB}")

ExternalProject_Add(wz_netcdf
  URL "${WZ_NETCDF_URL}"
  URL_HASH SHA256=${WZ_NETCDF_SHA256}
  DOWNLOAD_EXTRACT_TIMESTAMP ON
  DEPENDS wz_hdf5 ZLIB_zlib_impl
  CMAKE_GENERATOR "${CMAKE_GENERATOR}"
  CMAKE_ARGS ${WZ_DEP_COMMON_ARGS}
    -DHDF5_ROOT=${WZ_NC_PREFIX}
    -DCMAKE_PROJECT_INCLUDE=${CMAKE_CURRENT_LIST_DIR}/wz_find_zlib.cmake
    -DHDF5_USE_STATIC_LIBRARIES=ON
    -DNETCDF_ENABLE_HDF5=ON
    -DNETCDF_ENABLE_NETCDF4=ON
    -DNETCDF_ENABLE_DAP=OFF
    -DNETCDF_ENABLE_BYTERANGE=OFF
    -DNETCDF_ENABLE_REMOTE_FUNCTIONALITY=OFF
    -DNETCDF_ENABLE_NCZARR=OFF
    -DNETCDF_ENABLE_S3=OFF
    -DNETCDF_ENABLE_HDF4=OFF
    -DNETCDF_ENABLE_PARALLEL4=OFF
    -DNETCDF_ENABLE_PNETCDF=OFF
    -DNETCDF_ENABLE_PLUGINS=OFF
    -DNETCDF_ENABLE_FILTER_SZIP=OFF
    -DNETCDF_ENABLE_FILTER_BZ2=OFF
    -DNETCDF_ENABLE_FILTER_BLOSC=OFF
    -DNETCDF_ENABLE_FILTER_ZSTD=OFF
    -DNETCDF_ENABLE_FILTER_TESTING=OFF
    -DNETCDF_ENABLE_LIBXML2=OFF
    -DNETCDF_ENABLE_TESTS=OFF
    -DNETCDF_ENABLE_EXAMPLES=OFF
    -DNETCDF_BUILD_UTILITIES=OFF
    -DNETCDF_ENABLE_DOXYGEN=OFF
    -DNETCDF_ENABLE_LOGGING=OFF
    -DNETCDF_ENABLE_ATEXIT_FINALIZE=OFF
  BUILD_BYPRODUCTS "${WZ_NETCDF_LIB}")

file(MAKE_DIRECTORY "${WZ_NC_PREFIX}/include")
add_library(wz_netcdf_static INTERFACE)
add_dependencies(wz_netcdf_static wz_netcdf)
target_include_directories(wz_netcdf_static INTERFACE "${WZ_NC_PREFIX}/include")
# 정적 링크 순서: netcdf -> hdf5_hl -> hdf5 -> zlib
target_link_libraries(wz_netcdf_static INTERFACE
  "${WZ_NETCDF_LIB}" "${WZ_HDF5_HL_LIB}" "${WZ_HDF5_LIB}" ZLIB_zlib_impl)
if(WIN32)
  target_link_libraries(wz_netcdf_static INTERFACE shlwapi)
else()
  find_package(Threads REQUIRED)
  target_link_libraries(wz_netcdf_static INTERFACE Threads::Threads m ${CMAKE_DL_LIBS})
endif()
if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
  # 정적 의존성의 심볼을 공유 라이브러리 밖으로 내보내지 않는다(다른 HDF5/netCDF와 충돌 방지).
  target_link_options(wz_netcdf_static INTERFACE "LINKER:--exclude-libs,libnetcdf.a:libhdf5_hl.a:libhdf5.a")
endif()
