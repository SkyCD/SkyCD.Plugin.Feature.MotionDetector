#!/bin/sh
set -eu

source_dir=$1
destination_dir=$2
mkdir -p "$destination_dir"

for library in libavutil.60.dylib libswresample.6.dylib libavcodec.62.dylib libavformat.62.dylib libswscale.9.dylib; do
    source="$source_dir/$library"
    destination="$destination_dir/$library"
    cp "$source" "$destination"
    chmod u+w "$destination"

    # The package contains absolute install names from its build machine.
    dependencies=$(otool -L "$source")
    printf '%s\n' "$dependencies" | awk 'NR > 2 { print $1 }' | while IFS= read -r dependency; do
        case "$dependency" in
            /usr/lib/*|/System/Library/*|@*) continue ;;
        esac
        install_name_tool -change "$dependency" "@loader_path/${dependency##*/}" "$destination"
    done
    install_name_tool -id "@rpath/$library" "$destination"
    codesign --force --sign - "$destination"
done
