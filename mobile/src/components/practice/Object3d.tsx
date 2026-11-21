/**
 * The Practice tab's 3D objects (Icons8's Skeuomorphism set, 256 px PNGs in assets/practice-3d/): the things the
 * numbers count and the rewards, never the chrome. They carry the colour so the cards stay quiet; never in the tab
 * bar or a menu. Decorative: hidden from screen readers, the words beside them say what they are.
 */

import React from "react";
import { Image, type ImageStyle, type StyleProp } from "react-native";

const SOURCES = {
  fire: require("../../../assets/practice-objects/fire.png"),
  heart: require("../../../assets/practice-objects/heart.png"),
  jewel: require("../../../assets/practice-objects/jewel.png"),
  ribbon: require("../../../assets/practice-objects/ribbon.png"),
  chest: require("../../../assets/practice-objects/chest.png"),
  trophy: require("../../../assets/practice-objects/trophy.png"),
  piano: require("../../../assets/practice-objects/piano.png"),
  clef: require("../../../assets/practice-objects/clef.png"),
  book: require("../../../assets/practice-objects/book.png"),
  note: require("../../../assets/practice-objects/note.png"),
  lock: require("../../../assets/practice-objects/lock.png"),
  mic: require("../../../assets/practice-objects/mic.png"),
  headphones: require("../../../assets/practice-objects/headphones.png"),
} as const;

export type ObjectName = keyof typeof SOURCES;

export function Object3d({ name, size, style }: { name: ObjectName; size: number; style?: StyleProp<ImageStyle> }) {
  return (
    <Image
      source={SOURCES[name]}
      style={[{ width: size, height: size }, style]}
      resizeMode="contain"
      accessible={false}
      importantForAccessibility="no"
      fadeDuration={0}
    />
  );
}
